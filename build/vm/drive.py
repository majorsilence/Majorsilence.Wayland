# Types at the virtual machine started by run.sh, moves its pointer and takes pictures of its screen.
import json, os, socket, sys, time

out = sys.argv[1]
serial = os.path.join(out, "serial.log")

connection = socket.socket(socket.AF_UNIX)
for _ in range(100):
    try:
        connection.connect(os.path.join(out, "qmp"))
        break
    except OSError:
        time.sleep(0.1)
replies = connection.makefile("r")
replies.readline()


def command(name, **arguments):
    connection.sendall(json.dumps({"execute": name, "arguments": arguments}).encode() + b"\n")
    while True:
        reply = json.loads(replies.readline())
        if "error" in reply:
            raise RuntimeError(reply["error"])
        if "return" in reply:
            return reply["return"]


def events(*list_):
    command("input-send-event", events=list(list_))
    time.sleep(0.05)


def key(code, down):
    events({"type": "key", "data": {"down": down, "key": {"type": "qcode", "data": code}}})


def tap(code, *held):
    for modifier in held:
        key(modifier, True)
    key(code, True)
    key(code, False)
    for modifier in reversed(held):
        key(modifier, False)


def text(string):
    names = {" ": ("spc",), "-": ("minus",), "/": ("slash",), ".": ("dot",), ">": ("dot", "shift")}
    for character in string:
        tap(*names.get(character, (character,)))


def point(x, y):
    events(*({"type": "abs", "data": {"axis": axis, "value": int(value * 32767 / size)}}
             for axis, value, size in (("x", x, 1024), ("y", y, 768))))


def button(down, name="left"):
    events({"type": "btn", "data": {"down": down, "button": name}})


def picture(name):
    time.sleep(0.7)
    command("screendump", filename=os.path.join(out, name), format="png")


def wait_for(line, seconds=30):
    until = time.time() + seconds
    while time.time() < until:
        try:
            with open(serial, errors="replace") as log:
                if any(line == found.strip() for found in log):
                    return
        except OSError:
            pass
        time.sleep(0.2)
    picture("timeout.png")
    sys.exit(f"timed out waiting for '{line}'; see {serial}")


command("qmp_capabilities")
wait_for_start = time.time() + 30
while time.time() < wait_for_start:
    if os.path.exists(serial) and "Showing on" in open(serial, errors="replace").read():
        break
    time.sleep(0.2)
time.sleep(2)
picture("started.png")

text("echo typed-ok > /dev/ttys")
tap("backspace")
tap("s", "shift")
tap("0")
tap("ret")
wait_for("typed-ok")

# Drag the window by its title bar, then its bottom right corner.
point(200, 12)
button(True)
point(300, 62)
point(400, 112)
button(False)
picture("moved.png")
point(901, 583)
button(True)
point(801, 533)
point(701, 483)
button(False)
picture("resized.png")

# The relative mouse, from wherever the tablet left the pointer.
events({"type": "rel", "data": {"axis": "x", "value": 60}}, {"type": "rel", "data": {"axis": "y", "value": 40}})
picture("pointer.png")

# Nothing is let go: the machine is off as soon as the compositor is.
for code in ("ctrl", "alt", "backspace"):
    key(code, True)
wait_for("vm-done")
print(open(serial, errors="replace").read()[-1500:])
