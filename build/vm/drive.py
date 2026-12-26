# Types at the virtual machine started by run.sh, moves its pointer and takes pictures of its screen.
import json, os, re, socket, sys, time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import vnc

out, mode = sys.argv[1], sys.argv[2]
gpu = "gpu" in sys.argv[3:]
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
             for axis, value, size in (("x", x, 1280), ("y", y, 800))))


def button(down, name="left"):
    events({"type": "btn", "data": {"down": down, "button": name}})


def picture(name, head=0):
    time.sleep(0.7)
    if gpu:
        vnc.screen(os.path.join(out, f"vnc{head}"), os.path.join(out, name))
        return
    command("screendump", filename=os.path.join(out, name), format="png", device="gpu", head=head)


# Programs in the machine share its serial line, so what one says can land in the middle of another's line.
def wait_for(line, count=1, seconds=30):
    until = time.time() + seconds
    while time.time() < until:
        try:
            with open(serial, errors="replace") as log:
                if log.read().count(line) >= count:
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
wait_for("Drawing on the GPU" if gpu else "Drawing in memory")

text("echo typed-ok > /dev/ttys")
tap("backspace")
tap("s", "shift")
tap("0")
tap("ret")
wait_for("typed-ok")

if gpu:
    # A program drawing with OpenGL, which gives the compositor its buffers on the card. It opens over the
    # terminal; the compositor's shortcut closes it again.
    text("/opt/egl")
    tap("ret")
    time.sleep(5)
    picture("egl.png")
    tap("q", "meta_l")
    time.sleep(1)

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

def type_command(word):
    text(f"echo {word} > /dev/ttys")
    tap("backspace")
    tap("s", "shift")
    tap("0")
    tap("ret")
    wait_for(word)


def quit_compositor():
    for code in ("ctrl", "alt", "backspace"):
        key(code, True)


if mode == "logind":
    # To another console and back: the screen and the devices are handed over, and returned.
    tap("f2", "ctrl", "alt")
    wait_for("console tty2")
    picture("away.png")
    tap("f1", "ctrl", "alt")
    wait_for("console tty1", count=2)
    picture("back.png")
    type_command("back-ok")

    def lock_and_unlock(name):
        picture(f"{name}.png")
        tap("x")
        tap("ret")
        time.sleep(2)
        # Typing reaches the terminal again only if the screen really was unlocked.
        type_command(f"{name}-ok")

    text("loginctl lock-session")
    tap("ret")
    time.sleep(4)
    lock_and_unlock("locked")

    quit_compositor()
    wait_for("compositor exit 0")
    for code in ("ctrl", "alt", "backspace"):
        key(code, False)

    # The third compositor (the second is killed by the machine itself). Sleep comes last because QEMU's virtual
    # card shows nothing after waking, with us or without, and cannot be handed back: typing still gets through.
    wait_for("Showing on", count=3, seconds=60)
    time.sleep(3)
    # Asleep and awake again: it must have locked on the way down.
    text("systemctl suspend")
    tap("ret")
    until = time.time() + 30
    while command("query-status")["status"] != "suspended":
        if time.time() > until:
            picture("timeout.png")
            sys.exit(f"the machine did not suspend; see {serial}")
        time.sleep(0.2)
    command("system_wakeup")
    time.sleep(5)
    lock_and_unlock("woken")
    text("echo > /tmp/finished")
    tap("ret")
else:
    # Monitors come and go, as the kernel lets root pretend: foot runs as root here.
    def connector(number, state):
        text(f"echo {state} > /sys/class/drm/card0-")
        tap("v", "shift")
        text(f"irtual-{number}/status")
        tap("ret")
        # A forced status is not announced, as a real plug would be: udev is told to say so.
        text("udevadm trigger /sys/class/drm/card0")
        tap("ret")
        time.sleep(2)

    def size(name):
        with open(os.path.join(out, name), "rb") as image:
            header = image.read(24)
        return int.from_bytes(header[16:20], "big"), int.from_bytes(header[20:24], "big")

    # The compositor's own shortcuts: another terminal, another workspace and back, and close it again.
    tap("ret", "meta_l")
    time.sleep(3)
    picture("two-terminals.png")
    type_command("second-terminal-ok")
    tap("2", "meta_l")
    picture("workspace-2.png")
    tap("1", "meta_l")
    tap("q", "meta_l")
    time.sleep(1)
    picture("closed.png")
    type_command("first-terminal-ok")

    # A second monitor is left alone while the first stays; when that goes, the second takes over.
    connector(2, "on")
    connector(1, "off")
    wait_for("Now showing on Virtual-2 at 1024x768")
    picture("second.png", head=1)
    type_command("second-ok")
    print("second monitor:", size("second.png"))
    connector(1, "on")
    connector(2, "off")
    wait_for("Now showing on Virtual-1 at 1280x800")
    picture("first-again.png")
    type_command("first-ok")
    print("first monitor:", size("first-again.png"))
    if size("first-again.png") != (1280, 800) or size("second.png") != (1024, 768):
        sys.exit("the screen did not follow the monitor")
    # Nothing is let go: the machine is off as soon as the compositor is.
    quit_compositor()

wait_for("vm-done")
if mode == "logind":
    # The console's keyboard is off while the compositor runs, and on again after it leaves or is killed.
    states = re.findall("keyboard (on|off)", open(serial, errors="replace").read())
    if states != ["on", "off", "on", "off", "on", "off"]:
        sys.exit(f"the console's keyboard went: {states}")
print(open(serial, errors="replace").read()[-1500:])
