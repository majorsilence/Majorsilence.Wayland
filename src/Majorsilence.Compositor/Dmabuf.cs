using System.Runtime.InteropServices;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    // Buffers clients make on the GPU (linux-dmabuf). Without this their drivers render in software.
    internal sealed partial class Compositor
    {
        private const int MaxPlanes = 4;

        private readonly IGpu? _gpu;
        private readonly Dictionary<WlBuffer, IGpuBuffer> _gpuBuffers = new ();

        /// <summary>The imported buffer a <c>wl_buffer</c> stands for, or null if it is not one.</summary>
        public IGpuBuffer? GpuBufferOf (WlBuffer buffer) => _gpuBuffers.GetValueOrDefault (buffer);

        private void BindDmabuf (ZwpLinuxDmabufV1 dmabuf)
        {
            dmabuf.CreateParams += AcceptParameters;
            dmabuf.GetDefaultFeedback += SendFeedback;
            dmabuf.GetSurfaceFeedback += (feedback, _) => SendFeedback (feedback);

            // Older clients are told the formats at once; newer ones ask for feedback.
            if (dmabuf.Version < 4) {
                foreach (var (format, modifier) in _gpu!.Formats) {
                    if (dmabuf.Version >= 3)
                        dmabuf.Modifier (format, (uint) (modifier >> 32), (uint) modifier);
                    else
                        dmabuf.Format (format);
                }
            }
        }

        // One device, one set of formats, the same for every surface.
        private void SendFeedback (ZwpLinuxDmabufFeedbackV1 feedback)
        {
            var formats = _gpu!.Formats;
            using var table = new SharedMemory (formats.Count * 16);
            var entries = MemoryMarshal.Cast<byte, ulong> (table.AsSpan ());
            var indices = new ushort[formats.Count];
            for (var i = 0; i < formats.Count; i++) {
                // Sixteen bytes each: the format, padding, the modifier.
                entries[2 * i] = formats[i].Format;
                entries[2 * i + 1] = formats[i].Modifier;
                indices[i] = (ushort) i;
            }

            var device = _gpu.Device;
            var deviceBytes = MemoryMarshal.AsBytes (new ReadOnlySpan<ulong> (in device));
            feedback.FormatTable (table.Descriptor, (uint) table.Size);
            feedback.MainDevice (deviceBytes);
            feedback.TrancheTargetDevice (deviceBytes);
            feedback.TrancheFlags (0);
            feedback.TrancheFormats (MemoryMarshal.AsBytes (indices.AsSpan ()));
            feedback.TrancheDone ();
            feedback.Done ();
        }

        private void AcceptParameters (ZwpLinuxBufferParamsV1 parameters)
        {
            var planes = new DmabufPlane?[MaxPlanes];
            var modifier = DrmFormat.ImplicitModifier;
            var used = false;

            void CloseAll ()
            {
                for (var i = 0; i < MaxPlanes; i++) {
                    if (planes[i] is { } plane)
                        _ = close (plane.Descriptor);
                    planes[i] = null;
                }
            }

            void Error (ZwpLinuxBufferParamsV1Error error, string message) => parameters.PostError ((uint) error, message);

            parameters.Destroyed += CloseAll;
            parameters.Add += (descriptor, index, offset, stride, modifierHigh, modifierLow) => {
                var given = ((ulong) modifierHigh << 32) | modifierLow;
                string? wrong = null;
                var code = ZwpLinuxBufferParamsV1Error.AlreadyUsed;
                if (used)
                    wrong = "The parameters have already made a buffer.";
                else if (index >= MaxPlanes)
                    (code, wrong) = (ZwpLinuxBufferParamsV1Error.PlaneIdx, "There is no such plane.");
                else if (planes[index] is not null)
                    (code, wrong) = (ZwpLinuxBufferParamsV1Error.PlaneSet, "The plane has already been given.");
                else if (planes.Any (p => p is not null) && given != modifier)
                    (code, wrong) = (ZwpLinuxBufferParamsV1Error.InvalidFormat, "The planes differ in their modifier.");

                if (wrong is not null) {
                    _ = close (descriptor);
                    Error (code, wrong);
                    return;
                }

                planes[index] = new DmabufPlane (descriptor, offset, stride);
                modifier = given;
            };

            // Null on success. A protocol error has then been sent, or the client is to be told it failed.
            IGpuBuffer? Import (int width, int height, uint format, ZwpLinuxBufferParamsV1Flags flags, out bool refused)
            {
                refused = true;
                var count = Array.FindIndex (planes, p => p is null);
                count = count < 0 ? MaxPlanes : count;

                if (used)
                    Error (ZwpLinuxBufferParamsV1Error.AlreadyUsed, "The parameters have already made a buffer.");
                else if (count == 0 || planes.Skip (count).Any (p => p is not null))
                    Error (ZwpLinuxBufferParamsV1Error.Incomplete, "The planes must be given from the first, without gaps.");
                else if (!_gpu!.Formats.Any (f => f.Format == format))
                    Error (ZwpLinuxBufferParamsV1Error.InvalidFormat, "The format was not offered.");
                else if (width <= 0 || height <= 0 || width > Surface.MaxSize || height > Surface.MaxSize)
                    Error (ZwpLinuxBufferParamsV1Error.InvalidDimensions, "The size is not one a buffer can have.");
                else
                    refused = false;

                IGpuBuffer? imported = null;
                // Interlaced pictures are not something a desktop has to take.
                if (!refused && (flags & ~ZwpLinuxBufferParamsV1Flags.YInvert) == 0) {
                    imported = _gpu!.Import (new DmabufDescription (width, height, format, modifier,
                        (flags & ZwpLinuxBufferParamsV1Flags.YInvert) != 0, planes.Take (count).Select (p => p!.Value).ToArray ()));
                }

                used = true;
                CloseAll ();
                return imported;
            }

            parameters.CreateRequest += (width, height, format, flags) => {
                var imported = Import (width, height, format, flags, out var refused);
                if (refused)
                    return;

                if (imported is null) {
                    parameters.Failed ();
                    return;
                }

                var buffer = Server.CreateResource<WlBuffer> (parameters.Client, 1);
                Keep (buffer, imported);
                parameters.Created (buffer);
            };
            parameters.CreateImmed += (buffer, width, height, format, flags) => {
                var imported = Import (width, height, format, flags, out var refused);
                if (imported is not null)
                    Keep (buffer, imported);
                else if (!refused)
                    Error (ZwpLinuxBufferParamsV1Error.InvalidWlBuffer, "The buffer could not be imported.");
            };
        }

        private void Keep (WlBuffer buffer, IGpuBuffer imported)
        {
            _gpuBuffers[buffer] = imported;
            buffer.Destroyed += () => {
                _gpuBuffers.Remove (buffer);
                imported.Dispose ();
            };
        }

        [LibraryImport ("libc")]
        private static partial int close (int descriptor);
    }
}
