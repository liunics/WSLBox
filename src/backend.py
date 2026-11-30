"""Small WSL helper for the Windows file box. No dependency on the GTK UI."""

import json
import os
import sys
import base64
import hashlib
import ntpath
import re
import signal
import subprocess
import tempfile

ICON_SIZE = 64

if "WSLBOX_TRANSLATIONS" not in globals():
    from pathlib import Path as _LocalePath
    WSLBOX_TRANSLATIONS = json.loads((_LocalePath(__file__).parent / "locales" / "strings.json").read_text(encoding="utf-8-sig"))

def tr(key):
    language = "en-US" if os.environ.get("WSLBOX_LANGUAGE", "zh-CN").startswith("en") else "zh-CN"
    value = WSLBOX_TRANSLATIONS.get(key, {})
    return value.get(language, value.get("en-US", key))


# Source runs import the helper; Windows builds concatenate it ahead of this
# file so the portable app still needs only one backend.py.
if "InputMethodSession" not in globals():
    from input_methods import InputMethodSession

if "ThumbnailCache" not in globals():
    from thumbnails import ThumbnailCache


# A distro-wide user bus can inherit xrdp's DISPLAY and redirect activation.
# Keep one WSLg-only bus across helper restarts so application instances survive
# closing the Windows box and can be reused on the next launch.
_wslg_session_ready = False
_input_method_session = None


_desktop_session_keys = {
    "GDK_BACKEND", "QT_QPA_PLATFORM", "WAYLAND_SOCKET", "XAUTHORITY",
    "DBUS_SESSION_BUS_ADDRESS", "DBUS_SESSION_BUS_PID", "DBUS_SESSION_BUS_WINDOWID",
    "DBUS_STARTER_ADDRESS", "DBUS_STARTER_BUS_TYPE", "SESSION_MANAGER",
    "DESKTOP_AUTOSTART_ID", "DESKTOP_SESSION", "XDG_SEAT", "XDG_SEAT_PATH",
    "XDG_VTNR", "XDG_CURRENT_DESKTOP", "GNOME_KEYRING_CONTROL",
}


def desktop_session_variable(key):
    return key in _desktop_session_keys or key.startswith(("XRDP_", "XDG_SESSION_"))


def login_environment(source):
    """Read exported variables without letting profile output enter the worker protocol."""
    from pwd import getpwuid
    try:
        user = getpwuid(os.getuid())
        if not user.pw_shell:
            return {}
        with tempfile.TemporaryFile() as output:
            fd = output.fileno()
            capture = 'import os,sys;os.fdopen(int(sys.argv[1]),"wb").write(b"\\0".join(k+b"="+v for k,v in os.environb.items()))'
            command = "/usr/bin/python3 -IS -c '" + capture + "' " + str(fd)
            with subprocess.Popen([user.pw_shell, "-l", "-c", command], cwd=user.pw_dir, env=source,
                                  stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                                  pass_fds=(fd,), start_new_session=True) as shell:
                try:
                    if shell.wait(timeout=3) != 0:
                        return {}
                except subprocess.TimeoutExpired:
                    try:
                        os.killpg(shell.pid, signal.SIGKILL)
                    except ProcessLookupError:
                        pass
                    return {}
            output.seek(0)
            limit = 256 * 1024
            data = output.read(limit + 1)
        if len(data) > limit:
            return {}
        pairs = (item.partition(b"=") for item in data.split(b"\0"))
        return {os.fsdecode(key): os.fsdecode(value) for key, separator, value in pairs if separator}
    except (OSError, KeyError):
        return {}


def application_environment(source):
    base = wslg_environment(source)
    # File operations and application lookup must agree on XDG storage, while
    # the graphical transport must always use the WSLg session.
    protected = {
        "HOME", "USER", "LOGNAME", "SHELL", "PWD", "OLDPWD", "SHLVL", "_",
        "DISPLAY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR", "PULSE_SERVER",
        "PULSE_COOKIE", "PIPEWIRE_REMOTE", "XDG_DATA_HOME", "XDG_CONFIG_HOME",
        "XDG_DATA_DIRS", "XDG_CONFIG_DIRS", "XDG_CACHE_HOME", "XDG_STATE_HOME",
        "WSLENV", "WSL_DISTRO_NAME", "WSL_INTEROP", "WSLBOX_LANGUAGE",
    }
    login = login_environment(base)
    base.update((key, value) for key, value in login.items()
                if key not in protected and not desktop_session_variable(key) and not key.startswith("BASH_FUNC_"))
    return base


def wslg_environment(source):
    env = {key: value for key, value in source.items() if not desktop_session_variable(key)}
    env["DISPLAY"] = ":0"
    env["WAYLAND_DISPLAY"] = "/mnt/wslg/runtime-dir/wayland-0"
    env["XDG_RUNTIME_DIR"] = "/run/user/" + str(os.getuid()) + "/wslbox-session-v2/runtime"
    env["XDG_SESSION_TYPE"] = "wayland"
    return env


def private_bus(env, directory):
    """Create/reuse a private session bus without touching the user's bus.

    dbus-daemon's direct Exec activation uses this environment. In particular,
    do not enable systemd activation, whose user manager is shared with xrdp.
    The bus lives until WSL shuts down; leaving WSLBox must not close GUI apps.
    """
    import fcntl
    import stat
    def secure_directory(path):
        os.makedirs(path, mode=0o700, exist_ok=True)
        info = os.lstat(path)
        if not stat.S_ISDIR(info.st_mode) or info.st_uid != os.getuid() or info.st_mode & 0o077:
            raise RuntimeError(tr("backend.incorrect_permissions_on_the_wslbox_session_directory"))
    secure_directory(directory)
    # Portals, accessibility and keyring services must not reuse xrdp's
    # runtime sockets. Wayland uses an absolute WSLg path, so it still works.
    env["XDG_RUNTIME_DIR"] = os.path.join(directory, "runtime")
    secure_directory(env["XDG_RUNTIME_DIR"])
    address = "unix:path=" + os.path.join(directory, "bus")
    lock = os.open(os.path.join(directory, "lock"), os.O_CREAT | os.O_RDWR | os.O_NOFOLLOW, 0o600)
    with os.fdopen(lock, "w") as locked:
        fcntl.flock(locked, fcntl.LOCK_EX)
        def alive():
            try:
                result = subprocess.run([
                    "/usr/bin/dbus-send", "--bus=" + address,
                    "--dest=org.freedesktop.DBus", "--type=method_call",
                    "--print-reply", "--reply-timeout=1500", "/org/freedesktop/DBus",
                    "org.freedesktop.DBus.GetId"],
                    env=env, stdin=subprocess.DEVNULL, capture_output=True, timeout=3)
                return result.returncode == 0
            except (OSError, subprocess.TimeoutExpired):
                return False
        if not alive():
            socket_path = os.path.join(directory, "bus")
            if os.path.lexists(socket_path):
                info = os.lstat(socket_path)
                if not stat.S_ISSOCK(info.st_mode) or info.st_uid != os.getuid():
                    raise RuntimeError(tr("backend.invalid_wslbox_session_socket"))
                # Never unlink a live bus merely because an RPC was slow.
                import socket
                with socket.socket(socket.AF_UNIX) as probe:
                    probe.settimeout(1)
                    try:
                        probe.connect(socket_path)
                    except (ConnectionRefusedError, FileNotFoundError):
                        os.unlink(socket_path)
                    else:
                        raise RuntimeError(tr("backend.the_wslbox_session_is_temporarily_unresponsive_try_again_shortly"))
            try:
                result = subprocess.run([
                    "/usr/bin/dbus-daemon", "--session", "--fork", "--nopidfile",
                    "--address=" + address, "--print-address=1"],
                    env=env, stdin=subprocess.DEVNULL, capture_output=True, timeout=8)
            except (OSError, subprocess.TimeoutExpired) as exc:
                raise RuntimeError(tr("backend.could_not_start_the_private_wslbox_d_bus_session_install_dbus")) from exc
            if result.returncode != 0 or not alive():
                raise RuntimeError(tr("backend.could_not_start_the_private_wslbox_d_bus_session") + result.stderr.decode(errors="replace").strip())
    return address


def update_activation_environment(env):
    """Update only the private bus, without exposing variables in command arguments."""
    from gi.repository import Gio, GLib
    values = dict.fromkeys(InputMethodSession.IM_KEYS, "")
    for key, value in env.items():
        if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", key):
            continue
        try:
            value.encode("utf-8")
        except UnicodeError:
            continue
        values[key] = value
    try:
        flags = Gio.DBusConnectionFlags.AUTHENTICATION_CLIENT | Gio.DBusConnectionFlags.MESSAGE_BUS_CONNECTION
        connection = Gio.DBusConnection.new_for_address_sync(env["DBUS_SESSION_BUS_ADDRESS"], flags, None, None)
        try:
            connection.call_sync("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus",
                                 "UpdateActivationEnvironment", GLib.Variant("(a{ss})", (values,)),
                                 None, Gio.DBusCallFlags.NONE, 2000, None)
        finally:
            connection.close_sync(None)
        return True
    except GLib.Error:
        return False


def session_runtime(env):
    """Use a private fallback when a distro has no systemd user runtime."""
    import stat
    import tempfile
    standard = "/run/user/" + str(os.getuid())
    try:
        info = os.stat(standard)
        if stat.S_ISDIR(info.st_mode) and info.st_uid == os.getuid() and os.access(standard, os.W_OK):
            return env["XDG_RUNTIME_DIR"]
    except OSError:
        pass
    base = os.path.join(tempfile.gettempdir(), "wslbox-runtime-" + str(os.getuid()))
    os.makedirs(base, mode=0o700, exist_ok=True)
    info = os.lstat(base)
    if not stat.S_ISDIR(info.st_mode) or info.st_uid != os.getuid() or info.st_mode & 0o077:
        raise RuntimeError(tr("backend.incorrect_permissions_on_the_private_wslbox_runtime_directory"))
    return os.path.join(base, "session-v2", "runtime")


def ensure_wslg_session(prepare_apps=True):
    global _wslg_session_ready, _input_method_session
    if _wslg_session_ready:
        if _input_method_session is not None:
            _input_method_session.ensure(dict(os.environ), os.environ['XDG_RUNTIME_DIR'])
        return
    if not os.path.exists("/mnt/wslg/.X11-unix/X0"):
        raise RuntimeError(tr("backend.wslg_display_services_were_not_found_enable_wslg_in_windows"))
    env = application_environment(os.environ) if prepare_apps else wslg_environment(os.environ)
    if prepare_apps:
        _input_method_session = InputMethodSession(env)
        env = _input_method_session.environment(env)
    runtime = session_runtime(env)
    env["XDG_RUNTIME_DIR"] = runtime
    env["DBUS_SESSION_BUS_ADDRESS"] = private_bus(env, os.path.dirname(runtime))
    # Set before importing GIO: its default session-bus connection is cached.
    os.environ.clear()
    os.environ.update(env)
    if _input_method_session is not None:
        _input_method_session.activation_failed = not update_activation_environment(env)
        _input_method_session.ensure(env, runtime)
    _wslg_session_ready = True


def desktop_entry(path, glib):
    keyfile = glib.KeyFile()
    keyfile.load_from_file(path, glib.KeyFileFlags.NONE)
    group = "Desktop Entry"
    keys = set(keyfile.get_keys(group)[0])
    result = {key: keyfile.get_string(group, key) if key in keys else None
              for key in ("Type", "Icon", "URL")}
    if "Name" in keys:
        result["Name"] = keyfile.get_locale_string(group, "Name", None)
    return result


def open_target(path, gio, glib):
    """Resolve local .desktop links, preserving application-launch semantics."""
    seen = set()
    while path.endswith(".desktop"):
        identity = os.path.realpath(path)
        if identity in seen or len(seen) >= 16:
            raise ValueError(tr("backend.shortcut_links_form_a_cycle_and_cannot_be_opened"))
        seen.add(identity)
        entry = desktop_entry(path, glib)
        if entry["Type"] == "Application":
            handler = gio.DesktopAppInfo.new_from_filename(path)
            if handler is None:
                raise ValueError(tr("backend.could_not_read_this_application_shortcut"))
            return handler, None
        if entry["Type"] != "Link" or not entry["URL"]:
            raise ValueError(tr("backend.the_shortcut_needs_a_valid_type_and_url"))
        url = entry["URL"]
        from urllib.parse import urlsplit
        if urlsplit(url).scheme:
            target = gio.File.new_for_uri(url)
            local = target.get_path()
            if local is None:
                return None, url
            path = local
        else:
            path = os.path.normpath(os.path.join(os.path.dirname(path), url))
    target = gio.File.new_for_path(path)
    info = target.query_info("standard::content-type", gio.FileQueryInfoFlags.NONE, None)
    content_type = info.get_content_type()
    handler = gio.AppInfo.get_default_for_type(content_type, False) if content_type else None
    return handler, target.get_uri()


class LinuxIcons:
    """Render Linux GIcons once per distinct icon, not once per file."""
    def __init__(self, thumbnails=True):
        self.images = {}
        self.cache = {}
        self.gio = self.gtk = self.pixbuf = self.glib = None
        self.thumbnails = thumbnails
        self.thumbnail_cache = None
        try:
            # Match the X11 GTK settings and the user's LXDE icon theme.
            # WSLg's Wayland settings can otherwise choose a different theme.
            if os.environ.get("DISPLAY"):
                os.environ.setdefault("GDK_BACKEND", "x11")
            import gi
            gi.require_version("Gtk", "3.0")
            gi.require_version("GdkPixbuf", "2.0")
            from gi.repository import Gio, Gtk, GdkPixbuf, GLib
            self.gio, self.pixbuf, self.glib = Gio, GdkPixbuf, GLib
            if Gtk.init_check([])[0]:
                self.gtk = Gtk
            if thumbnails:
                self.thumbnail_cache = ThumbnailCache(Gio, GdkPixbuf)
        except (ImportError, ValueError):
            pass

    def describe(self, path, original_name=None, defer_thumbnail=False):
        if self.gio is None:
            return {}
        try:
            info = self.gio.File.new_for_path(path).query_info(
                "standard::icon,standard::content-type,standard::display-name", 0, None)
            icon = info.get_icon()
            name = info.get_display_name()
            link = os.path.islink(path)
            is_launcher = (original_name or path).endswith(".desktop")
            if is_launcher:
                entry = desktop_entry(path, self.glib)
                name = entry.get("Name")
                if entry["Icon"]:
                    icon = (self.gio.FileIcon.new(self.gio.File.new_for_path(entry["Icon"]))
                            if os.path.isabs(entry["Icon"]) else self.gio.ThemedIcon.new(entry["Icon"]))
                link = link or entry["Type"] == "Link"
            if os.path.isdir(path) and os.path.ismount(path) and path != "/":
                try:
                    icon = self.gio.File.new_for_path(path).find_enclosing_mount(None).get_icon() or icon
                except Exception:
                    pass
            if link:
                emblem = self.gio.Emblem.new(self.gio.ThemedIcon.new("emblem-symbolic-link"))
                icon = self.gio.EmblemedIcon.new(icon, emblem)
            mime = info.get_content_type() or ""
            key, pending = None, False
            cache = self.thumbnail_cache
            if cache is not None and not os.path.isdir(path) and not is_launcher:
                pix = None if defer_thumbnail else cache.cached(path)
                if pix is not None:
                    key = self.encode_pixbuf(pix, "thumb", link)
                if key is None:
                    pending = cache.eligible(path, mime)
            return {"ContentType": mime, "IconKey": key or self.render(icon),
                    "DisplayName": name, "CanThumbnail": pending}
        except Exception:
            return {}

    def render(self, icon):
        if icon is None:
            return None
        identity = icon.to_string()
        if identity in self.cache:
            return self.cache[identity]
        key = None
        try:
            pix = None
            if self.gtk is not None:
                theme = self.gtk.IconTheme.get_default()
                found = None
                if isinstance(icon, self.gio.ThemedIcon):
                    # Prefer the exact MIME icon in inherited themes before
                    # accepting a generic icon from the current theme.
                    for name in icon.get_names():
                        found = theme.lookup_icon(name, ICON_SIZE, self.gtk.IconLookupFlags.FORCE_SIZE)
                        if found is not None:
                            break
                else:
                    found = theme.lookup_by_gicon(icon, ICON_SIZE, self.gtk.IconLookupFlags.FORCE_SIZE)
                if found is not None:
                    pix = found.load_icon()
            if pix is None and isinstance(icon, self.gio.FileIcon):
                pix = self.pixbuf.Pixbuf.new_from_file_at_size(icon.get_file().get_path(), ICON_SIZE, ICON_SIZE)
            if pix is not None:
                key = self.encode_pixbuf(pix, "linux")
        except Exception:
            pass
        self.cache[identity] = key
        return key

    def encode_pixbuf(self, pix, prefix, link=False):
        width, height = pix.get_width(), pix.get_height()
        scale = min(ICON_SIZE / max(1, width), ICON_SIZE / max(1, height))
        width, height = max(1, round(width * scale)), max(1, round(height * scale))
        pix = pix.scale_simple(width, height, self.pixbuf.InterpType.BILINEAR)
        canvas = self.pixbuf.Pixbuf.new(self.pixbuf.Colorspace.RGB, True, 8, ICON_SIZE, ICON_SIZE)
        canvas.fill(0)
        pix.copy_area(0, 0, width, height, canvas, (ICON_SIZE - width) // 2, (ICON_SIZE - height) // 2)
        if link and self.gtk is not None:
            try:
                emblem = self.gtk.IconTheme.get_default().load_icon("emblem-symbolic-link", 18, self.gtk.IconLookupFlags.FORCE_SIZE)
                emblem.composite(canvas, ICON_SIZE - 18, ICON_SIZE - 18, 18, 18, ICON_SIZE - 18, ICON_SIZE - 18,
                                 1, 1, self.pixbuf.InterpType.BILINEAR, 255)
            except Exception:
                pass
        ok, data = canvas.save_to_bufferv("png", [], [])
        if not ok:
            return None
        key = prefix + "-" + hashlib.sha256(data).hexdigest()
        self.images[key] = {"Key": key, "Png": base64.b64encode(data).decode("ascii")}
        return key


def folder_path(value):
    if not value or not os.path.isabs(value):
        raise ValueError(tr("backend.enter_an_absolute_wsl_folder_path_starting_with"))
    return "/" + os.path.normpath(value).lstrip("/")


_mount_snapshot = (None, [])


def windows_mounts():
    """Read the actual DrvFs mount points and the mounts that cover them."""
    global _mount_snapshot
    try:
        with open("/proc/self/mountinfo", encoding="utf-8", errors="surrogateescape") as mounts:
            contents = mounts.read()
    except OSError:
        return []
    if contents == _mount_snapshot[0]:
        return _mount_snapshot[1]

    def unescape(value):
        return re.sub(r"\\([0-7]{3})", lambda match: chr(int(match[1], 8)), value)

    points = {}
    for line in contents.split("\n"):
        mount, _, filesystem = line.partition(" - ")
        fields, fs = mount.split(), filesystem.split()
        if len(fields) < 5 or len(fs) < 3:
            continue
        root, point, source = map(unescape, (fields[3], fields[4], fs[1]))
        options = fs[2].split(",")
        windows = None
        if fs[0] == "drvfs" or (fs[0] == "9p" and any(
                "aname=drvfs" in option.split(";") for option in options)):
            if ntpath.splitdrive(source)[0] and ntpath.isabs(source):
                windows = ntpath.join(source, root.lstrip("/").replace("/", "\\")) if root != "/" else source
        points[point] = windows
    native_roots = [point for point, windows in points.items() if windows is not None]
    result = [{"LinuxPath": point, "WindowsPath": windows}
              for point, windows in points.items()
              if windows is not None or any(path_under(point, root) for root in native_roots)]
    result.sort(key=lambda mount: len(mount["LinuxPath"]), reverse=True)
    _mount_snapshot = contents, result
    return result


def path_under(path, root):
    return path == root or path.startswith(root.rstrip("/") + "/")


def windows_folder(value):
    """Resolve the Windows folder in this mount namespace before checking access."""
    mounts = windows_mounts()
    value = ntpath.normpath(value)
    key = ntpath.normcase(value).rstrip("\\")
    try:
        result = subprocess.run(["/usr/bin/wslpath", "-a", "-u", value], stdin=subprocess.DEVNULL,
                                stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, check=True, timeout=3)
        path = folder_path(os.fsdecode(result.stdout).rstrip("\n"))
    except (OSError, subprocess.SubprocessError, ValueError):
        path = None

    # wslpath can suggest a path on an unmounted drive. Confirm its mount, and
    # also handle manually mounted shares that wslpath cannot translate.
    if path is not None:
        mount = next((m for m in mounts if path_under(path, m["LinuxPath"])), None)
        if mount and mount["WindowsPath"]:
            suffix = path[len(mount["LinuxPath"]):].lstrip("/").replace("/", "\\")
            if ntpath.normcase(ntpath.join(mount["WindowsPath"], suffix)).rstrip("\\") == key:
                return path
    for mount in mounts:
        if not mount["WindowsPath"]:
            continue
        native_root = mount["WindowsPath"].rstrip("\\")
        root = ntpath.normcase(native_root)
        if key == root or key.startswith(root + "\\"):
            path = os.path.join(mount["LinuxPath"], value[len(native_root):].lstrip("\\").replace("\\", "/"))
            path = folder_path(path)
            if next(m for m in mounts if path_under(path, m["LinuxPath"])) is mount:
                return path
    raise ValueError(tr("backend.windows_folder_not_mounted"))


def folder_location(path):
    return {"Path": path, "ShellFolder": os.path.realpath(path), "WindowsMounts": windows_mounts()}


def hidden_names(path):
    """Use the same file attributes as the GTK file chooser."""
    try:
        from gi.repository import Gio
    except ImportError:
        return set()

    directory = Gio.File.new_for_path(path)
    children = directory.enumerate_children(
        "standard::name,standard::is-hidden,standard::is-backup",
        Gio.FileQueryInfoFlags.NOFOLLOW_SYMLINKS,
        None,
    )
    try:
        return {info.get_name() for info in children if info.get_is_hidden() or info.get_is_backup()}
    finally:
        children.close(None)


def scan_folder(path, show_hidden):
    entries = {}
    with os.scandir(path) as scan:
        hidden = set() if show_hidden else hidden_names(path)
        for item in scan:
            if not show_hidden and (item.name.startswith(".") or item.name in hidden):
                continue
            signature = None
            try:
                is_dir = item.is_dir()
                source = item.stat(follow_symlinks=False)
                signature = (source.st_dev, source.st_ino, source.st_mode,
                             source.st_size, source.st_mtime_ns, source.st_ctime_ns)
                if item.is_symlink():
                    try:
                        target = item.stat()
                        signature += (target.st_ino, target.st_mode, target.st_size,
                                      target.st_mtime_ns, target.st_ctime_ns)
                    except OSError:
                        pass
            except OSError:
                is_dir = False
            entry = {"Name": item.name, "Path": item.path,
                     "IsDirectory": is_dir, "IsLink": item.is_symlink(),
                     "Size": signature[3] if signature else 0,
                     "Modified": signature[4] if signature else 0}
            entries[item.path] = (signature, entry)
    return entries


def list_folder(value, thumbnails=True, show_hidden=False, previous=None, revision=None):
    path = folder_path(value)
    scanned = scan_folder(path, show_hidden)
    signatures = {name: signature for name, (signature, _) in scanned.items()}
    changes = [entry for name, (signature, entry) in scanned.items()
               if previous is None or signature is None or name not in previous or previous[name] != signature]
    if changes:
        icons = LinuxIcons(thumbnails)
        for entry in changes:
            entry.update(icons.describe(entry["Path"], defer_thumbnail=revision is not None))
        images = list(icons.images.values())
    else:
        images = []
    changes.sort(key=lambda item: (not item["IsDirectory"], item["Name"].casefold(), item["Name"]))
    reply = dict(folder_location(path), Entries=changes, Icons=images)
    if previous is not None:
        reply["RemovedPaths"] = list(previous.keys() - scanned.keys())
    if revision is not None:
        reply["Revision"] = revision
        return reply, signatures
    return reply


def thumbnail_batch(value):
    paths = json.loads(value)
    if not isinstance(paths, list) or len(paths) > 4:
        raise ValueError(tr("backend.at_most_four_files_are_allowed_per_thumbnail_batch"))
    icons = LinuxIcons()
    result = []
    if icons.thumbnail_cache is not None:
        for value in paths:
            path = folder_path(value)
            try:
                info = icons.gio.File.new_for_path(path).query_info("standard::content-type", 0, None)
                pix = icons.thumbnail_cache.generate(path, info.get_content_type() or "")
                if pix is not None:
                    key = icons.encode_pixbuf(pix, "thumb", os.path.islink(path))
                    result.append({"Path": path, "IconKey": key})
            except Exception:
                continue
    return {"Thumbnails": result, "Icons": list(icons.images.values())}


def detached_handler(handler, gio, glib, use_x11=False):
    """Non-D-Bus GUI children must outlive the short wsl.exe request session."""
    desktop_type = getattr(gio, "DesktopAppInfo", None)
    if desktop_type is None or not isinstance(handler, desktop_type):
        return handler
    if handler.get_boolean("DBusActivatable"):
        return handler
    filename = handler.get_filename()
    command = handler.get_string("Exec")
    if not filename or not command or not os.path.exists("/usr/bin/setsid"):
        return handler
    keyfile = glib.KeyFile()
    keyfile.load_from_file(filename, glib.KeyFileFlags.NONE)
    # A keyfile-created app has no desktop filename for expansion of %k.
    command = command.replace("%k", glib.shell_quote(filename))
    if use_x11:
        command = "/usr/bin/env GDK_BACKEND=x11 " + command
    keyfile.set_string("Desktop Entry", "Exec", "/usr/bin/setsid --fork --wait -- " + command)
    return gio.DesktopAppInfo.new_from_keyfile(keyfile) or handler


def open_linux(value, application=None, set_default=False, use_x11=False):
    ensure_wslg_session()
    from gi.repository import Gio, GLib

    path = folder_path(value)
    if application is None:
        handler, uri = open_target(path, Gio, GLib)
    else:
        handler = Gio.DesktopAppInfo.new(application)
        if handler is None:
            raise ValueError(tr("backend.the_selected_linux_application_is_no_longer_installed_choose_ano"))
        target = Gio.File.new_for_path(path)
        uri = target.get_uri()
        if set_default:
            info = target.query_info("standard::content-type", Gio.FileQueryInfoFlags.NONE, None)
            content_type = info.get_content_type()
            if not content_type or not handler.set_as_default_for_type(content_type):
                raise ValueError(tr("backend.could_not_set_the_linux_default_application_for_this_file_type"))
    return launch_request(handler, uri, Gio, GLib, use_x11) if use_x11 else launch_request(handler, uri, Gio, GLib)


class ApplicationStartupError(RuntimeError):
    pass


def check_application_startup(handler, uri, GLib):
    """Observe early process failures while preserving GIO launch semantics."""
    import tempfile
    import threading
    import time

    children = []

    def started(_handler, pid, _data):
        finished = threading.Event()
        result = []

        def reap():
            try:
                _, status = os.waitpid(pid, 0)
                if os.WIFEXITED(status):
                    result.append(os.WEXITSTATUS(status))
                elif os.WIFSIGNALED(status):
                    result.append(128 + os.WTERMSIG(status))
            except ChildProcessError:
                pass
            finally:
                finished.set()

        threading.Thread(target=reap, daemon=True).start()
        children.append((finished, result))

    uris = uri if isinstance(uri, list) else [uri] if uri is not None else []
    flags = GLib.SpawnFlags.DO_NOT_REAP_CHILD
    launch_with_fds = getattr(handler, "launch_uris_as_manager_with_fds", None)
    with tempfile.TemporaryFile() as stderr:
        if launch_with_fds is not None:
            launched = launch_with_fds(uris, None, flags, None, None, started, None, -1, -1, stderr.fileno())
        else:
            launched = handler.launch_uris_as_manager(uris, None, flags, None, None, started, None)
        if not launched:
            raise RuntimeError(tr("backend.the_default_application_did_not_accept_the_request"))
        deadline = time.monotonic() + 0.8
        for finished, result in children:
            finished.wait(max(0, deadline - time.monotonic()))
            if finished.is_set() and result and result[0]:
                message = tr("backend.application_startup_exit").format(handler.get_display_name(), result[0])
                length = os.fstat(stderr.fileno()).st_size
                raw = os.pread(stderr.fileno(), 4096, max(0, length - 4096))
                lines = [line.strip() for line in raw.decode("utf-8", errors="replace").splitlines() if line.strip()]
                if lines:
                    message += "\n" + "\n".join(lines[-6:])[-1200:]
                raise ApplicationStartupError(message)


def launch_request(handler, uri, Gio, GLib, use_x11=False):
    original = handler
    if handler is not None:
        handler = detached_handler(handler, Gio, GLib, use_x11)
    if use_x11 and handler is original:
        raise RuntimeError(tr("backend.x11_retry_unavailable"))
    # GUI children must neither consume the private request channel nor inherit
    # response pipes that could keep a short-lived request waiting for EOF.
    sys.stdout.flush()
    saved = [os.dup(0), os.dup(1), os.dup(2)]
    try:
        with open(os.devnull, "r+b") as sink:
            os.dup2(sink.fileno(), 0)
            os.dup2(sink.fileno(), 1)
            os.dup2(sink.fileno(), 2)
            if handler is not original:
                check_application_startup(handler, uri, GLib)
            else:
                await_application(Gio, GLib, handler, uri)
    finally:
        for fd, original in zip((0, 1, 2), saved):
            os.dup2(original, fd)
            os.close(original)
    response = {"Ok": True, "Application": handler.get_display_name() if handler else tr("backend.system_default_application")}
    if _input_method_session is not None:
        warning = _input_method_session.status()['warning']
        if warning: response['InputMethodWarning'] = tr('backend.ime_' + warning)
    return response


def await_application(gio, glib, handler, uri):
    """Keep the helper alive until D-Bus activation acknowledges the open.

    AppInfo.launch() can return before its async D-Bus Open request has been
    processed. A short-lived CLI must run the main context and await finish.
    """
    loop = glib.MainLoop()
    cancel = gio.Cancellable()
    state = {"done": False, "timed_out": False, "error": None}

    def completed(_source, result, _data):
        try:
            ok = (handler.launch_uris_finish(result) if handler is not None
                  else gio.AppInfo.launch_default_for_uri_finish(result))
            if not ok:
                raise RuntimeError(tr("backend.the_default_application_did_not_accept_the_request"))
        except Exception as exc:
            state["error"] = exc
        state["done"] = True
        loop.quit()

    def timed_out():
        state["timed_out"] = True
        state["error"] = TimeoutError(tr("backend.the_linux_default_application_timed_out_check_that_it_can_start_"))
        cancel.cancel()
        loop.quit()
        return False

    timeout = glib.timeout_add(12000, timed_out)
    try:
        if handler is not None:
            uris = uri if isinstance(uri, list) else [uri] if uri is not None else []
            handler.launch_uris_async(uris, None, cancel, completed, None)
        else:
            gio.AppInfo.launch_default_for_uri_async(uri, None, cancel, completed, None)
        if not state["done"]:
            loop.run()
    finally:
        if not state["timed_out"]:
            glib.source_remove(timeout)
    if state["error"] is not None:
        raise state["error"]


def linux_applications(value):
    from gi.repository import Gio
    path = folder_path(value)
    info = Gio.File.new_for_path(path).query_info("standard::content-type", Gio.FileQueryInfoFlags.NONE, None)
    content_type = info.get_content_type() or "application/octet-stream"
    default = Gio.AppInfo.get_default_for_type(content_type, False)
    default_id = default.get_id() if default else None
    suggested = Gio.AppInfo.get_all_for_type(content_type)
    recommended = {app.get_id() for app in suggested}
    if default_id:
        recommended.add(default_id)
    apps = ([default] if default else []) + list(suggested) + list(Gio.AppInfo.get_all())
    icons = LinuxIcons(False)
    result, seen = [], set()
    for app in apps:
        identity = app.get_id()
        if not identity or identity in seen or not isinstance(app, Gio.DesktopAppInfo):
            continue
        if identity not in recommended and not app.should_show():
            continue
        seen.add(identity)
        result.append({"Id": identity, "Name": app.get_display_name(),
                       "Command": app.get_commandline() or app.get_executable() or "",
                       "IconKey": icons.render(app.get_icon()),
                       "Recommended": identity in recommended, "IsDefault": identity == default_id})
    result.sort(key=lambda app: (not app["IsDefault"], not app["Recommended"], app["Name"].casefold()))
    return {"Applications": result, "ContentType": content_type, "Icons": list(icons.images.values())}


def entry_name(value):
    if not isinstance(value, str) or not value or value in (".", "..") or any(c in value for c in ("/", "\0", "\r", "\n")):
        raise ValueError(tr("backend.a_name_is_required_it_cannot_contain_or_line_breaks"))
    return value


def file_action(command, value):
    from gi.repository import Gio
    import shutil
    import stat
    payload = json.loads(value)
    if not isinstance(payload, dict):
        raise ValueError(tr("backend.invalid_file_operation_request"))
    if command in ("trash", "delete-permanently"):
        paths = payload.get("Paths")
        if not isinstance(paths, list) or not paths or len(paths) > 32:
            raise ValueError(tr("backend.each_file_operation_batch_needs_1_to_32_paths"))
        # Validate the entire batch before moving any item.
        paths = [folder_path(path) for path in paths]
        if "/" in paths:
            raise ValueError(tr("backend.the_filesystem_root_cannot_be_deleted"))
        failures, completed = [], 0
        for path in paths:
            try:
                if command == "trash":
                    if not Gio.File.new_for_path(path).trash(None):
                        raise RuntimeError(tr("backend.could_not_move_the_item_to_linux_trash_the_file_was_kept"))
                else:
                    mode = os.lstat(path).st_mode
                    if stat.S_ISDIR(mode):
                        shutil.rmtree(path)
                    else:
                        os.unlink(path)
                completed += 1
            except Exception as exc:
                failures.append({"Path": path, "Error": str(exc)})
        return {"Ok": not failures, "Completed": completed, "Failures": failures}
    path = folder_path(payload.get("Path"))
    name = entry_name(payload.get("Name"))
    if command == "mkdir":
        target = os.path.join(path, name)
        os.mkdir(target)
    elif command == "rename":
        if path == "/":
            raise ValueError(tr("backend.the_filesystem_root_cannot_be_renamed"))
        target = os.path.join(os.path.dirname(path), name)
        if path != target:
            # GIO's no-overwrite move preserves symlinks and rejects existing
            # destinations, including dangling symlinks. Never os.rename over it.
            Gio.File.new_for_path(path).move(Gio.File.new_for_path(target), Gio.FileCopyFlags.NONE, None, None, None)
    else:
        raise ValueError(tr("backend.unknown_file_operation"))
    return {"Ok": True, "Path": target}


def home_trash_root():
    data = os.environ.get("XDG_DATA_HOME", "")
    if not os.path.isabs(data):
        data = os.path.expanduser("~/.local/share")
    return os.path.join(data, "Trash")


def home_trash_original(name):
    from urllib.parse import unquote
    root = home_trash_root()
    with open(os.path.join(root, "info", name + ".trashinfo"), encoding="utf-8") as info:
        if info.readline().strip() != "[Trash Info]":
            return ""
        for line in info:
            if line.startswith("Path="):
                original = unquote(line[5:].rstrip("\r\n"))
                if not original or "\0" in original or ".." in original.split("/"):
                    return ""
                return os.path.normpath(os.path.join(os.path.dirname(root), original))
    return ""


def trash_location(token):
    from gi.repository import Gio
    if not isinstance(token, str):
        raise ValueError(tr("backend.invalid_file_operation_request"))
    kind, separator, path = token.partition(":")
    parts = path.split("/")
    if not separator or kind not in ("gio", "home") or any(
            not part or part in (".", "..") or "\0" in part for part in parts):
        raise ValueError(tr("backend.invalid_file_operation_request"))
    if kind == "gio":
        location = Gio.File.new_for_uri("trash:///")
    else:
        root = home_trash_root()
        files = os.path.join(root, "files")
        if os.path.islink(root) or os.path.islink(files) or os.path.islink(os.path.join(root, "info")):
            raise ValueError(tr("backend.invalid_file_operation_request"))
        location = Gio.File.new_for_path(files)
    flags = Gio.FileQueryInfoFlags.NOFOLLOW_SYMLINKS
    for index, part in enumerate(parts):
        location = location.get_child(part)
        if index < len(parts) - 1 and location.query_file_type(flags, None) != Gio.FileType.DIRECTORY:
            raise ValueError(tr("backend.invalid_file_operation_request"))
    return kind, parts, location


def trash_local_path(kind, parts, item):
    from gi.repository import Gio
    if kind == "home":
        return item.get_path()
    _, _, top = trash_location("gio:" + parts[0])
    target = top.query_info("standard::target-uri", Gio.FileQueryInfoFlags.NOFOLLOW_SYMLINKS, None)
    uri = target.get_attribute_string("standard::target-uri")
    base = Gio.File.new_for_uri(uri).get_path() if uri else None
    return os.path.join(base, *parts[1:]) if base else None


def list_trash(directory=None):
    from gi.repository import Gio, GLib
    attributes = "standard::name,standard::display-name,standard::type,standard::size,standard::icon,standard::target-uri,trash::orig-path"
    flags = Gio.FileQueryInfoFlags.NOFOLLOW_SYMLINKS
    kind = "gio"
    local_root = None
    if directory:
        kind, parts, root = trash_location(directory)
        local_root = trash_local_path(kind, parts, root)
        if root.query_file_type(flags, None) != Gio.FileType.DIRECTORY:
            raise ValueError(tr("backend.invalid_file_operation_request"))
    else:
        root = Gio.File.new_for_uri("trash:///")
    try:
        enumerator = root.enumerate_children(attributes, flags, None)
    except GLib.Error as exc:
        if directory or not exc.matches(Gio.io_error_quark(), Gio.IOErrorEnum.NOT_SUPPORTED):
            raise
        kind = "home"
        root = Gio.File.new_for_path(os.path.join(home_trash_root(), "files"))
        try:
            enumerator = root.enumerate_children(attributes, flags, None)
        except GLib.Error as missing:
            if missing.matches(Gio.io_error_quark(), Gio.IOErrorEnum.NOT_FOUND):
                return {"Entries": []}
            raise
    entries = []
    icons = LinuxIcons(thumbnails=False)
    try:
        while True:
            info = enumerator.next_file(None)
            if info is None:
                break
            name = info.get_name()
            label = info.get_display_name() or name
            original = info.get_attribute_byte_string("trash::orig-path")
            if isinstance(original, bytes):
                original = os.fsdecode(original)
            if kind == "home" and not directory:
                try:
                    original = home_trash_original(name)
                except (OSError, UnicodeError):
                    pass
                if original:
                    label = os.path.basename(original) or label
            child = root.get_child(name)
            local = child.get_path()
            if local_root:
                local = os.path.join(local_root, name)
            elif not local:
                uri = info.get_attribute_string("standard::target-uri")
                local = Gio.File.new_for_uri(uri).get_path() if uri else None
            details = icons.describe(local, os.path.basename(original) if original else name) if local else {}
            token = (directory + "/" if directory else kind + ":") + name
            entries.append({"Name": name, "DisplayName": label, "TrashId": token,
                            "IconKey": details.get("IconKey") or icons.render(info.get_icon()),
                            "Path": original or root.get_child(name).get_uri(),
                            "IsDirectory": info.get_file_type() == Gio.FileType.DIRECTORY,
                            "Size": info.get_size()})
    finally:
        enumerator.close(None)
    return {"Entries": entries, "Icons": list(icons.images.values())}


def open_trashed_file(token, use_x11=False):
    from gi.repository import Gio, GLib
    kind, parts, item = trash_location(token)
    flags = Gio.FileQueryInfoFlags.NOFOLLOW_SYMLINKS
    if item.query_file_type(flags, None) == Gio.FileType.DIRECTORY:
        raise ValueError(tr("backend.invalid_file_operation_request"))
    local = trash_local_path(kind, parts, item)
    if local:
        return open_linux(local, use_x11=use_x11)
    return launch_request(item.query_default_handler(None), item.get_uri(), Gio, GLib, use_x11)


def change_trash(command, payload):
    from gi.repository import Gio
    import shutil
    import stat
    request = json.loads(payload)
    tokens = request.get("Paths") if isinstance(request, dict) else None
    if not isinstance(tokens, list) or not tokens or len(tokens) > 32:
        raise ValueError(tr("backend.each_file_operation_batch_needs_1_to_32_paths"))
    items = [trash_location(token) for token in tokens]
    if any(len(parts) != 1 for _, parts, _ in items):
        raise ValueError(tr("backend.invalid_file_operation_request"))
    completed, failures = 0, []
    for kind, parts, item in items:
        try:
            if command == "restore-trash":
                original = (home_trash_original(parts[0]) if kind == "home"
                    else item.query_info("trash::orig-path", Gio.FileQueryInfoFlags.NOFOLLOW_SYMLINKS, None)
                        .get_attribute_byte_string("trash::orig-path"))
                if isinstance(original, bytes):
                    original = os.fsdecode(original)
                if not original or not os.path.isabs(original) or original == "/":
                    raise ValueError(tr("backend.trash_original_missing"))
                # Keep GIO's no-overwrite behavior for an occupied destination.
                flags = Gio.FileCopyFlags.NOFOLLOW_SYMLINKS
                if kind == "home":
                    flags |= Gio.FileCopyFlags.NO_FALLBACK_FOR_MOVE
                if not item.move(Gio.File.new_for_path(original), flags, None, None, None):
                    raise RuntimeError(tr("backend.trash_change_failed"))
            elif kind == "home":
                path = item.get_path()
                if stat.S_ISDIR(os.lstat(path).st_mode):
                    shutil.rmtree(path)
                else:
                    os.unlink(path)
            elif not item.delete(None):
                raise RuntimeError(tr("backend.trash_change_failed"))
            completed += 1
            if kind == "home":
                try:
                    os.unlink(os.path.join(home_trash_root(), "info", parts[0] + ".trashinfo"))
                except FileNotFoundError:
                    pass
        except Exception as exc:
            failures.append({"Path": parts[0], "Error": str(exc)})
    return {"Ok": not failures, "Completed": completed, "Failures": failures}


def open_trash():
    ensure_wslg_session()
    from gi.repository import Gio, GLib
    handler = Gio.AppInfo.get_default_for_type("inode/directory", False)
    return launch_request(handler, "trash:///", Gio, GLib)


def diagnose_environment():
    import shutil
    checks = []
    def check(name, ok, detail, required=True):
        checks.append({"Name": name, "Ok": bool(ok), "Details": detail, "Required": required})
    check("Python 3", sys.version_info >= (3, 8), sys.version.split()[0])
    check("WSLg", os.path.exists("/mnt/wslg/.X11-unix/X0") and os.path.exists("/mnt/wslg/runtime-dir/wayland-0"),
          tr("backend.requires_windows_wsl2_wslg_graphics"))
    gi_ok = False
    try:
        import gi
        gi.require_version("Gtk", "3.0")
        gi.require_version("GdkPixbuf", "2.0")
        from gi.repository import Gio
        gi_ok = True
    except (ImportError, ValueError):
        pass
    check("GIO / GTK 3", gi_ok, "Ubuntu / Debian: python3-gi gir1.2-gtk-3.0")
    check("D-Bus", shutil.which("dbus-daemon") and shutil.which("dbus-send"), "Ubuntu / Debian: dbus")
    check("setsid", os.path.exists("/usr/bin/setsid"), tr("backend.used_to_launch_linux_gui_applications_independently"))
    check(tr("backend.thumbnail_generator"), shutil.which("gdk-pixbuf-thumbnailer"), tr("backend.optional_libgdk_pixbuf2_0_bin"), False)
    im = InputMethodSession(os.environ)
    command = im.PROVIDERS[im.provider][0] if im.provider else None
    installed = bool(command and shutil.which(command))
    running = bool(im.provider and any(p['provider'] == im.provider for p in im._running()))
    im_detail = (im.provider or im.state) + (': ' + (shutil.which(command) or 'not installed') if command else '')
    if installed: im_detail += '; ' + ('WSLg service running' if running else 'WSLg service not running (started on app launch)')
    check(tr('backend.ime_label'), installed and running, im_detail, False)
    return {"Ok": all(c["Ok"] for c in checks if c["Required"]), "Distro": os.environ.get("WSL_DISTRO_NAME", ""),
            "Home": os.path.expanduser("~"), "Checks": checks}


def distribution_icon():
    from configparser import ConfigParser, Error
    try:
        config = ConfigParser(interpolation=None)
        config.read("/etc/wsl-distribution.conf", encoding="utf-8")
        icon = config.get("shortcut", "icon", fallback="")
        if os.path.isabs(icon) and icon.lower().endswith(".ico") and os.path.isfile(icon):
            return icon
    except (OSError, UnicodeError, Error):
        pass
    try:
        with open("/etc/os-release", encoding="utf-8") as release:
            for line in release:
                if line.startswith("ID="):
                    distro = line[3:].strip().strip("\"'").lower()
                    if re.fullmatch(r"[a-z0-9][a-z0-9._-]*", distro):
                        icon = os.path.join("/usr/share/wsl", distro + ".ico")
                        if os.path.isfile(icon):
                            return icon
                    break
    except (OSError, UnicodeError):
        pass
    return None


def main(argv, show_hidden=False):
    command = argv[0] if argv else "info"
    if command == "doctor":
        return diagnose_environment()
    if command == "applications" and len(argv) == 2:
        return linux_applications(argv[1])
    if command in ("trash", "delete-permanently", "rename", "mkdir") and len(argv) == 2:
        return file_action(command, argv[1])
    if command == "open-trash":
        return open_trash()
    if command == "list-trash":
        return list_trash(argv[1] if len(argv) == 2 else None)
    if command == "users":
        import pwd
        accounts = pwd.getpwall()
        names = {account.pw_name for account in accounts
                 if account.pw_uid >= 1000 and account.pw_uid != 65534
                 and os.path.basename(account.pw_shell) not in ("nologin", "false")}
        names.add(pwd.getpwuid(os.getuid()).pw_name)
        return {"Users": sorted(names)}
    if command == "trash-folder":
        path = os.path.join(home_trash_root(), "files")
        if len(argv) == 2:
            from gi.repository import Gio
            kind, parts, item = trash_location(argv[1])
            if item.query_file_type(Gio.FileQueryInfoFlags.NOFOLLOW_SYMLINKS, None) != Gio.FileType.DIRECTORY:
                raise ValueError(tr("backend.invalid_file_operation_request"))
            path = trash_local_path(kind, parts, item)
        if not path or not os.path.isdir(path):
            raise ValueError(tr("backend.trash_folder_missing"))
        return folder_location(path)
    if command == "info":
        import pwd
        return {"Distro": os.environ.get("WSL_DISTRO_NAME", ""), "DistributionIcon": distribution_icon(),
                "Home": os.path.expanduser("~"), "User": pwd.getpwuid(os.geteuid()).pw_name}
    if command in ("folder-info", "windows-folder-info") and len(argv) == 2:
        path = windows_folder(argv[1]) if command == "windows-folder-info" else folder_path(argv[1])
        try:
            with os.scandir(path) as scan:
                next(scan, None)
        except FileNotFoundError:
            raise ValueError(tr("backend.the_folder_does_not_exist_choose_another_folder"))
        except NotADirectoryError:
            raise ValueError(tr("backend.the_selected_path_is_not_a_folder"))
        except PermissionError:
            raise ValueError(tr("backend.you_do_not_have_permission_to_read_this_folder_choose_an_accessi"))
        return folder_location(path)
    if command == "list" and len(argv) == 2:
        return list_folder(argv[1], show_hidden=show_hidden)
    if command == "list-icons" and len(argv) == 2:
        return list_folder(argv[1], False, show_hidden=show_hidden)
    if command == "thumbnails" and len(argv) == 2:
        return thumbnail_batch(argv[1])
    if command == "open" and len(argv) == 2:
        return open_linux(argv[1])
    raise ValueError("Unknown command or missing path")


def serve_open(trash_read=False):
    """A private stdin/stdout request channel for warmed file opening and trash operations."""
    ensure_wslg_session(prepare_apps=not trash_read)
    from gi.repository import Gio, GLib
    print(json.dumps({"Ready": True, "Pid": os.getpid()}), flush=True)
    for line in sys.stdin:
        line = line.lstrip("\ufeff")
        if not line.strip():
            continue
        try:
            request = json.loads(line)
            if not isinstance(request, dict):
                raise ValueError("Invalid open request")
            command = request.get("Command", "open")
            if trash_read and command not in ("list-trash", "trash-folder"):
                raise ValueError("Invalid trash read request")
            use_x11 = request.get("UseX11", False)
            if not isinstance(use_x11, bool):
                raise ValueError("Invalid X11 launch flag")
            if command in ("open-trash", "list-trash", "trash-folder", "open-trashed-file", "restore-trash", "purge-trash"):
                path = request.get("Path")
                if command == "open-trash":
                    response = open_trash()
                elif command == "list-trash":
                    response = list_trash(path)
                elif command == "trash-folder":
                    response = main([command, path])
                elif command == "open-trashed-file":
                    response = open_trashed_file(path, use_x11)
                else:
                    response = change_trash(command, path)
                print(json.dumps(response, ensure_ascii=False), flush=True)
                continue
            if command == "applications" and isinstance(request.get("Path"), str):
                print(json.dumps(linux_applications(request["Path"]), ensure_ascii=False), flush=True)
                continue
            if command != "open" or not isinstance(request.get("Path"), str):
                raise ValueError("Invalid open request")
            context = GLib.MainContext.default()
            while context.pending():
                context.iteration(False)
            application = request.get("Application")
            if application is not None and not isinstance(application, str):
                raise ValueError("Invalid application ID")
            if not isinstance(request.get("SetDefault", False), bool):
                raise ValueError("Invalid default application flag")
            response = open_linux(request["Path"], application, request.get("SetDefault", False), use_x11)
        except ApplicationStartupError as exc:
            response = {"Error": str(exc), "StartupFailed": True}
        except Exception as exc:
            response = {"Error": str(exc)}
        print(json.dumps(response, ensure_ascii=False), flush=True)


def serve_metadata(thumbnails=False):
    """Warm file operations; never activate GUI apps on the icon environment."""
    from gi.repository import GLib
    allowed = {"thumbnails"} if thumbnails else {"info", "folder-info", "windows-folder-info", "list", "list-icons", "applications", "rename", "mkdir", "trash", "users", "trash-folder"}
    import uuid
    snapshots = {}
    requests = 0
    print(json.dumps({"Ready": True, "Pid": os.getpid()}), flush=True)
    for line in sys.stdin:
        line = line.lstrip("\ufeff")
        if not line.strip():
            continue
        try:
            request = json.loads(line)
            if not isinstance(request, dict) or request.get("Command") not in allowed:
                raise ValueError("Invalid metadata request")
            context = GLib.MainContext.default()
            while context.pending():
                context.iteration(False)
            command = request["Command"]
            value = request.get("Path")
            if command not in ("info", "users", "trash-folder") and not isinstance(value, str):
                raise ValueError("Missing request path")
            show_hidden = request.get("ShowHidden", False)
            if not isinstance(show_hidden, bool):
                raise ValueError("Invalid hidden-files preference")
            if command in ("list", "list-icons"):
                key = (command, folder_path(value), show_hidden)
                token, saved_signatures = snapshots.get(key, (None, None))
                previous = saved_signatures
                # Periodically reread presentation metadata for theme or association changes.
                requests += 1
                if not token or token != request.get("Revision") or requests % 24 == 0:
                    previous = None
                revision = uuid.uuid4().hex
                response, signatures = list_folder(value, command == "list", show_hidden, previous, revision)
                if token and signatures == saved_signatures:
                    revision = response["Revision"] = token
                snapshots.pop(key, None)
                if len(snapshots) >= 16:
                    snapshots.pop(next(iter(snapshots)))
                snapshots[key] = (revision, signatures)
            else:
                response = main([command] + ([value] if value is not None else []), show_hidden=show_hidden)
        except Exception as exc:
            response = {"Error": str(exc)}
        print(json.dumps(response, ensure_ascii=False), flush=True)


if __name__ == "__main__":
    if sys.argv[1:] in (["serve-open"], ["serve-open", "--trash-read"], ["serve-metadata"], ["serve-thumbnails"]):
        try:
            mode = sys.argv[1]
            if mode == "serve-open":
                serve_open(trash_read=len(sys.argv) == 3)
            else:
                serve_metadata(mode == "serve-thumbnails")
        except Exception as exc:
            print(json.dumps({"Error": str(exc)}, ensure_ascii=False), flush=True)
            sys.exit(1)
        sys.exit(0)
    try:
        result = main(sys.argv[1:])
    except Exception as exc:
        print(json.dumps({"Error": str(exc)}, ensure_ascii=False))
        sys.exit(1)
    print(json.dumps(result, ensure_ascii=False))
