# A picture of the virtual machine's screen over VNC: QEMU's own screendump cannot read one drawn by the card.
import socket, struct, zlib


def screen(path, filename):
    connection = socket.socket(socket.AF_UNIX)
    connection.settimeout(20)
    connection.connect(path)
    stream = connection.makefile("rb")

    def read(length):
        data = stream.read(length)
        if len(data) != length:
            raise RuntimeError("the VNC server hung up")
        return data

    version = read(12)
    connection.sendall(version)
    read(read(1)[0])                      # the kinds of security, of which "none" is asked for
    connection.sendall(b"\x01")
    if struct.unpack(">I", read(4))[0] != 0:
        raise RuntimeError("the VNC server refused")
    connection.sendall(b"\x01")           # share the screen
    width, height = struct.unpack(">HH", read(4))
    read(16)
    read(struct.unpack(">I", read(4))[0])
    # Four bytes a pixel, blue first, sent as they are; and tell us if the size changes.
    connection.sendall(struct.pack(">B3xBBBBHHHBBB3x", 0, 32, 24, 0, 1, 255, 255, 255, 16, 8, 0))
    connection.sendall(struct.pack(">BxHii", 2, 2, 0, -223))
    connection.sendall(struct.pack(">BBHHHH", 3, 0, 0, 0, width, height))
    pixels = bytearray(width * height * 4)
    while True:
        kind = read(1)[0]
        if kind == 2:                     # a bell
            continue
        if kind == 3:                     # text cut
            read(3)
            read(struct.unpack(">I", read(4))[0])
            continue
        read(1)
        drawn = False
        for _ in range(struct.unpack(">H", read(2))[0]):
            x, y, w, h, encoding = struct.unpack(">HHHHi", read(12))
            if encoding == -223:
                width, height = w, h
                pixels = bytearray(width * height * 4)
                connection.sendall(struct.pack(">BBHHHH", 3, 0, 0, 0, width, height))
                continue
            data = read(w * h * 4)
            for row in range(h):
                start = ((y + row) * width + x) * 4
                pixels[start:start + w * 4] = data[row * w * 4:(row + 1) * w * 4]
            drawn = True
        if drawn:
            break

    connection.close()
    rgb = bytearray()
    for row in range(height):
        line = pixels[row * width * 4:(row + 1) * width * 4]
        out = bytearray(width * 3)
        out[0::3], out[1::3], out[2::3] = line[2::4], line[1::4], line[0::4]
        rgb += b"\x00" + out

    def chunk(name, body):
        return struct.pack(">I", len(body)) + name + body + struct.pack(">I", zlib.crc32(name + body))

    with open(filename, "wb") as image:
        image.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
                    + chunk(b"IDAT", zlib.compress(bytes(rgb))) + chunk(b"IEND", b""))
