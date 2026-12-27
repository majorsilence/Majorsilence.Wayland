using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Majorsilence.Compositor.Hardware
{
    // The parts of the kernel's mode-setting interface (drm/drm_mode.h) that showing a picture takes.
    internal static unsafe class Drm
    {
        public static readonly nuint GetResources = ReadWrite<CardResources> (0xA0);
        public static readonly nuint GetCrtc = ReadWrite<Crtc> (0xA1);
        public static readonly nuint SetCrtc = ReadWrite<Crtc> (0xA2);
        public static readonly nuint SetCursor = ReadWrite<Cursor> (0xA3);
        public static readonly nuint SetGamma = ReadWrite<Lut> (0xA5);
        public static readonly nuint GetEncoder = ReadWrite<Encoder> (0xA6);
        public static readonly nuint GetConnector = ReadWrite<Connector> (0xA7);
        public static readonly nuint AddFramebuffer = ReadWrite<Framebuffer> (0xAE);
        public static readonly nuint RemoveFramebuffer = ReadWrite<uint> (0xAF);
        public static readonly nuint PageFlip = ReadWrite<Flip> (0xB0);
        public static readonly nuint CreateDumb = ReadWrite<DumbBuffer> (0xB2);
        public static readonly nuint MapDumb = ReadWrite<DumbMap> (0xB3);
        public static readonly nuint DestroyDumb = ReadWrite<uint> (0xB4);

        public static readonly nuint AddFramebuffer2 = ReadWrite<Framebuffer2> (0xB8);

        public const uint WithModifiers = 1 << 1;
        public const uint CursorBuffer = 1;
        public const uint PageFlipEvent = 1;
        public const uint FlipComplete = 2;
        public const uint Connected = 1;
        public const uint PreferredMode = 1 << 3;

        // _IOWR('d', number, T)
        private static nuint ReadWrite<T> (uint number) where T : unmanaged
            => (3u << 30) | ((uint) Unsafe.SizeOf<T> () << 16) | ('d' << 8) | number;

        [StructLayout (LayoutKind.Sequential)]
        public struct CardResources
        {
            public ulong Framebuffers, Crtcs, Connectors, Encoders;
            public uint FramebufferCount, CrtcCount, ConnectorCount, EncoderCount;
            public uint MinWidth, MaxWidth, MinHeight, MaxHeight;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Mode
        {
            public uint Clock;
            public ushort Width, HSyncStart, HSyncEnd, HTotal, HSkew;
            public ushort Height, VSyncStart, VSyncEnd, VTotal, VScan;
            public uint Refresh, Flags, Type;
            public fixed byte Name[32];
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Crtc
        {
            public ulong Connectors;
            public uint ConnectorCount, Id, FramebufferId, X, Y, GammaSize, ModeValid;
            public Mode Mode;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Cursor
        {
            public uint Flags, CrtcId;
            public int X, Y;
            public uint Width, Height, Handle;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Lut
        {
            public uint CrtcId, Size;
            public ulong Red, Green, Blue;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Connector
        {
            public ulong Encoders, Modes, Properties, PropertyValues;
            public uint ModeCount, PropertyCount, EncoderCount;
            public uint EncoderId, Id, Type, TypeId;
            public uint Connection, WidthMm, HeightMm, Subpixel, Pad;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Encoder
        {
            public uint Id, Type, CrtcId, PossibleCrtcs, PossibleClones;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Framebuffer
        {
            public uint Id, Width, Height, Pitch, BitsPerPixel, Depth, Handle;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Framebuffer2
        {
            public uint Id, Width, Height, Format, Flags;
            public fixed uint Handles[4];
            public fixed uint Pitches[4];
            public fixed uint Offsets[4];
            public fixed ulong Modifiers[4];
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct DumbBuffer
        {
            public uint Height, Width, BitsPerPixel, Flags, Handle, Pitch;
            public ulong Size;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct DumbMap
        {
            public uint Handle, Pad;
            public ulong Offset;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Flip
        {
            public uint CrtcId, FramebufferId, Flags, Reserved;
            public ulong UserData;
        }
    }
}
