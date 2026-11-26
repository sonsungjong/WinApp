"""Windows playback regressions. Requires pywin32, websockets >= 12 and FFmpeg.

Run: python Tests/test_playback.py --exe NextVideoPlayer.exe --ffmpeg ffmpeg
Pass --previous-exe with the 1.0.1 player to also check settings migration.
"""

import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import ctypes
import json
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import time
import unittest
import urllib.request
import uuid

import pywintypes
import win32api
import win32con as wc
import win32event
import win32gui as gui
import win32process
import win32service
from websockets.sync.client import connect

EXE = Path(__file__).resolve().parents[1] / "NextVideoPlayer.exe"
FFMPEG = "ffmpeg"
PREVIOUS_EXE = None


def wait_for(check, description, timeout=8):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        result = check()
        if result:
            return result
        time.sleep(0.05)
    raise AssertionError(f"Timed out waiting for {description}")


def create_media(folder, ffmpeg):
    captions = folder / "input.srt"
    captions.write_text("1\n00:00:00,000 --> 00:00:22,000\nEmbedded caption\n", encoding="utf-8")
    mkv = folder / "여러 트랙.mkv"
    mp4 = folder / "옛 자막.mp4"
    run = [ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error"]
    subprocess.run(run + [
        "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=10",
        "-f", "lavfi", "-i", "anullsrc=r=22050:cl=mono", "-i", str(captions),
        "-map", "0:v", "-map", "1:a", "-map", "1:a", "-map", "2:s", "-map", "2:s",
        "-c:v", "mpeg4", "-g", "10", "-c:a", "aac", "-c:s", "srt", "-t", "24",
        "-metadata:s:a:0", "title=Main audio", "-metadata:s:a:1", "title=Commentary",
        "-metadata:s:s:0", "title=First caption", "-metadata:s:s:1", "title=Second caption",
        str(mkv),
    ], check=True)
    subprocess.run(run + ["-i", str(mkv), "-map", "0:v", "-c", "copy", str(mp4)], check=True)
    return mkv, mp4


def click(hwnd, x, y):
    dpi = ctypes.windll.user32.GetDpiForWindow(hwnd)
    point = win32api.MAKELONG(round(x * dpi / 96), round(y * dpi / 96))
    gui.SendMessage(hwnd, wc.WM_LBUTTONDOWN, wc.MK_LBUTTON, point)
    gui.SendMessage(hwnd, wc.WM_LBUTTONUP, 0, point)


class Player:
    def __init__(self, desktop, pid, port):
        self.desktop = desktop
        self.pid = pid
        self.port = port
        self.ws = None

    def window(self, class_name):
        try:
            handles = self.desktop.EnumDesktopWindows()
        except pywintypes.error as error:
            if error.winerror == 0:  # The desktop has no windows yet.
                return None
            raise
        for handle in handles:
            hwnd = int(handle)
            if (win32process.GetWindowThreadProcessId(hwnd)[1] == self.pid
                    and gui.GetClassName(hwnd) == class_name):
                return hwnd
        return None

    def command(self, **fields):
        request_id = uuid.uuid4().hex
        self.ws.send(json.dumps({"type": "all", "requestId": request_id, **fields}))
        while True:
            reply = json.loads(self.ws.recv(timeout=5))
            if reply.get("requestId") == request_id:
                if not reply["ok"]:
                    raise AssertionError(reply)
                return reply["state"]

    def open(self, *files, pos=6):
        self.command(files=[str(path) for path in files], playback="paused", positionMs=pos * 1000)
        self.at_position(pos)

    def at_position(self, seconds):
        def arrived():
            state = self.command()
            if state["mediaError"]:
                raise AssertionError(state)
            return state["ready"] and abs(state["positionMs"] - seconds * 1000) < 250
        wait_for(arrived, f"position {seconds}s")

    def menu_command(self, command):
        gui.PostMessage(self.main, wc.WM_COMMAND, command, 0)

    @contextmanager
    def context_menu(self):
        # Read the actual Win32 context menu, including libmpv's selected flags.
        gui.PostMessage(self.main, wc.WM_CONTEXTMENU, self.main, -1)
        popup = wait_for(lambda: self.window("#32768"), "context menu")
        items = {}

        def visit(menu):
            for index in range(gui.GetMenuItemCount(menu)):
                child = gui.GetSubMenu(menu, index)
                if child:
                    visit(child)
                    continue
                command = gui.GetMenuItemID(menu, index)
                label = ctypes.create_unicode_buffer(512)
                ctypes.windll.user32.GetMenuStringW(menu, index, label, len(label), wc.MF_BYPOSITION)
                checked = bool(gui.GetMenuState(menu, index, wc.MF_BYPOSITION) & wc.MF_CHECKED)
                items[command] = (label.value, checked)

        try:
            visit(gui.SendMessage(popup, 0x01E1, 0, 0))  # MN_GETHMENU
            yield items
        finally:
            gui.PostMessage(self.main, wc.WM_CANCELMODE, 0, 0)
            wait_for(lambda: not self.window("#32768"), "context menu to close")

    def popup(self):
        with self.context_menu() as items:
            return items

    def bookmarks(self):
        self.menu_command(240)
        return wait_for(lambda: self.window("NextVideoPlayer_BookmarkWnd"), "bookmark editor")

    def note(self, dialog, text):
        edit = gui.GetDlgItem(dialog, 2)
        gui.SendMessage(edit, wc.WM_SETTEXT, 0, text)
        gui.PostMessage(edit, wc.WM_KEYDOWN, wc.VK_RETURN, 0)


class PlaybackTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.files = tempfile.TemporaryDirectory(prefix="nvp-media-")
        cls.addClassCleanup(cls.files.cleanup)
        cls.mkv, cls.mp4 = create_media(Path(cls.files.name), FFMPEG)
        cls.desktop_name = "NvpPlayback" + uuid.uuid4().hex
        cls.desktop = win32service.CreateDesktop(cls.desktop_name, 0, 0x1FF, None)
        cls.addClassCleanup(cls.desktop.CloseDesktop)

    def setUp(self):
        folder = tempfile.TemporaryDirectory(prefix="nvp-profile-")
        self.addCleanup(folder.cleanup)
        self.profile = Path(folder.name)

    @contextmanager
    def player(self, name="player.ini", language=None, exe=None):
        exe = exe or EXE
        config = self.profile / name
        if config.exists():
            port = int(next(s[5:] for s in config.read_text().splitlines() if s.startswith("Port=")))
        else:
            with socket.socket() as listener:
                listener.bind(("127.0.0.1", 0))
                port = listener.getsockname()[1]
            general = f"[General]\nLanguage={language}\n" if language else ""
            config.write_text(f"{general}[Playback]\nMuted=1\n[API]\nEnabled=1\nIP=127.0.0.1\nPort={port}\n")
        startup = win32process.STARTUPINFO()
        startup.lpDesktop = self.desktop_name
        process, thread, pid, _ = win32process.CreateProcess(
            str(exe), subprocess.list2cmdline([str(exe), "--config", str(config)]),
            None, None, False, 0, None, str(exe.parent), startup)
        thread.Close()
        app = Player(self.desktop, pid, port)
        try:
            app.main = wait_for(lambda: app.window("NEXTVIDEOPLAYER"), "main window", 15)

            def connected():
                try:
                    return connect(f"ws://127.0.0.1:{port}/api/v1", open_timeout=1)
                except OSError:
                    return None
            app.ws = wait_for(connected, "local API")
            app.command(subscribe=False)
            yield app
        finally:
            if app.ws:
                app.ws.close()
            main = app.window("NEXTVIDEOPLAYER")
            if main:
                gui.PostMessage(main, wc.WM_CLOSE, 0, 0)
            try:
                if win32event.WaitForSingleObject(process, 5000) == win32event.WAIT_TIMEOUT:
                    win32process.TerminateProcess(process, 1)
                    win32event.WaitForSingleObject(process, 5000)
                    self.fail("Player did not exit after closing its main window")
                self.assertEqual(win32process.GetExitCodeProcess(process), 0)
            finally:
                process.Close()

    def history(self):
        return json.loads((self.profile / "history.json").read_text(encoding="utf-8"))

    def test_language_and_playback(self):
        def check_language(app, lang):
            expected = "일시정지" if lang == "ko" else "Paused"
            wait_for(lambda: expected in gui.GetWindowText(app.main), lang + " window title")
            with urllib.request.urlopen(f"http://127.0.0.1:{app.port}/", timeout=3) as response:
                self.assertIn(f'<html lang="{lang}">'.encode(), response.read())

        system_ko = ctypes.windll.kernel32.GetUserDefaultUILanguage() & 0x3ff == 0x12
        default, other = ("ko", "en") if system_ko else ("en", "ko")
        with self.player() as app:
            app.open(self.mkv)
            check_language(app, default)
            for lang in (other, default, other):
                app.menu_command(233)
                dialog = wait_for(lambda: app.window("NextVideoPlayer_SettingsWnd"), "settings")
                click(dialog, 354, 84)  # View tab
                click(dialog, 150 if lang == "ko" else 450, 331)
                click(dialog, 545, 453)  # Save
                check_language(app, lang)
            state = app.command(volume=31, speed=2, muted=True, playback="playing")
            self.assertEqual((state["volume"], state["speed"], state["muted"]), (31, 2, True))
            wait_for(lambda: app.command()["positionMs"] > 6500, "advancing video")
            self.assertEqual(app.command(playback="stopped")["playback"], "stopped")
        with self.player() as app:
            app.open(self.mkv)
            check_language(app, other)

    def test_mkv_tracks(self):
        with self.player() as app:
            app.open(self.mkv)
            for base, title, off in ((1100, "Commentary", 243), (1200, "Second caption", 244)):
                self.assertIn(title, app.popup()[base + 1][0])
                for command in (base + 1, off, base):
                    app.menu_command(command)
                    self.assertTrue(app.popup()[command][1], f"unchecked track command {command}")

    def test_ab_repeat_and_window_controls(self):
        with self.player() as app:
            app.open(self.mkv, self.mp4, pos=4)
            app.menu_command(215)  # Set A
            app.command(positionMs=6000)
            app.at_position(6)
            app.menu_command(216)  # Set B
            state = app.command(positionMs=4500, speed=4, playback="playing", fullscreen=True, topMost=True)
            self.assertTrue(state["fullscreen"] and state["topMost"])
            previous = 4500
            loops = 0
            deadline = time.monotonic() + 5
            while loops < 2 and time.monotonic() < deadline:
                position = app.command()["positionMs"]
                if position < previous - 500:
                    loops += 1
                    self.assertGreaterEqual(position, 3750)
                previous = position
                time.sleep(0.04)
            self.assertEqual(loops, 2)
            app.menu_command(217)  # Clear A-B
            state = app.command(fullscreen=False, topMost=False)
            self.assertFalse(state["fullscreen"] or state["topMost"])
            wait_for(lambda: app.command()["positionMs"] > 6500, "playback past B")

    def test_failed_media_then_replacement(self):
        unavailable = self.profile / "unsupported.mp4"
        unavailable.write_text("This file contains no video.")
        with self.player() as app:
            app.command(files=[str(unavailable)], positionMs=13000)
            wait_for(lambda: app.command()["mediaError"], "unsupported media error")
            app.command(files=[str(self.mkv)], playback="paused", positionMs=14000)
            app.command(files=[str(self.mp4)], playback="paused")
            app.at_position(0)
            state = app.command()
            self.assertEqual(state["file"], str(self.mp4))
            self.assertFalse(state["mediaError"])

    def test_legacy_smi(self):
        smi = self.mp4.with_suffix(".smi")
        self.addCleanup(smi.unlink, missing_ok=True)
        body = "  <!-- legacy -->\n<SYNC Start=0><P>테스트 자막\n<SYNC Start=21000><P>&nbsp;"
        for encoding in ("cp949", "utf-16", "utf-16-be"):
            with self.subTest(encoding=encoding):
                original = (b"\xfe\xff" if encoding == "utf-16-be" else b"") + body.encode(encoding)
                smi.write_bytes(original)
                with self.player() as app:
                    app.open(self.mp4)
                    self.assertIn(smi.name, app.popup()[1200][0])
                    self.assertTrue(app.popup()[1200][1])
                    normalized = list((Path(tempfile.gettempdir()) / "NextVideoPlayer" / "subs")
                                      .glob(f"sub_{app.pid}_*.smi"))
                    self.assertEqual(len(normalized), 1)
                    decoded = subprocess.run([
                        FFMPEG, "-nostdin", "-loglevel", "error", "-i", str(normalized[0]),
                        "-map", "0:s:0", "-f", "srt", "-",
                    ], capture_output=True, check=True).stdout.decode("utf-8")
                    self.assertIn("테스트 자막", decoded)
                    self.assertIn("00:00:00,000 --> 00:00:21,000", decoded)
                self.assertFalse(normalized[0].exists())
                self.assertEqual(smi.read_bytes(), original)

    def test_bookmark_edit_jump_delete_and_reopen(self):
        key = str(self.mkv).lower()
        with self.player(language="en") as app:
            app.open(self.mkv)
            dialog = app.bookmarks()
            app.note(dialog, "한글 note")
            wait_for(lambda: self.history()["bookmarks"].get(key), "saved note")
            click(dialog, 480, 240)  # Edit the first bookmark.
            app.note(dialog, "편집")
            wait_for(lambda: self.history()["bookmarks"][key][0]["note"] == "편집", "edited note")
            gui.PostMessage(dialog, wc.WM_CLOSE, 0, 0)
            app.command(positionMs=12000)
            app.at_position(12)
            app.popup()
            app.menu_command(1300)
            app.at_position(6)
            app.command(positionMs=10000)
            app.at_position(10)
        self.assertAlmostEqual(self.history()["resumePositions"][key], 10, delta=0.25)
        with self.player() as app:
            app.open(self.mkv, pos=12)
            self.assertIn("편집", str(app.popup()))
            dialog = app.bookmarks()
            click(dialog, 540, 240)  # The manual bookmark at 6s precedes the auto bookmark at 10s.
            wait_for(lambda: key not in self.history()["bookmarks"], "deleted bookmark")
            gui.PostMessage(dialog, wc.WM_CLOSE, 0, 0)

    def test_file_switch_and_natural_end(self):
        key = str(self.mkv).lower()
        with self.player() as app:
            app.open(self.mkv, self.mp4, pos=8)
            app.command(playlistIndex=1, playback="paused")
            app.at_position(0)
            self.assertAlmostEqual(self.history()["resumePositions"][key], 8, delta=0.25)
            app.command(playlistIndex=0, playback="paused", positionMs=8000)
            app.at_position(8)
            # A large seek to EOF can complete before another position sample.
            app.command(positionMs=23950, speed=4, playback="playing")
            wait_for(lambda: app.command()["file"] == str(self.mp4), "automatic playlist advance")
            self.assertNotIn(key, self.history()["resumePositions"])

    def test_bookmark_jump_after_stop(self):
        with self.player() as app:
            app.open(self.mkv, pos=8)
            app.command(playback="stopped")
            self.assertIn(1300, app.popup())
            app.menu_command(1300)
            wait_for(lambda: app.command()["ready"], "stopped video to reopen at the bookmark")
            state = app.command(playback="paused")
            self.assertAlmostEqual(state["positionMs"], 8000, delta=500)

    def test_bookmark_dialog_on_media_change(self):
        with self.player() as app:
            app.open(self.mkv, self.mp4)
            app.bookmarks()
            app.command(playlistIndex=1, playback="paused", positionMs=9000)
            app.at_position(9)
            wait_for(lambda: not app.window("NextVideoPlayer_BookmarkWnd"), "old file's bookmark dialog to close")

    def test_file_change_with_context_menu_open(self):
        with self.player() as app:
            app.open(self.mkv, self.mp4)
            dialog = app.bookmarks()
            app.note(dialog, "first file only")
            wait_for(lambda: self.history()["bookmarks"], "first file's bookmark")
            gui.PostMessage(dialog, wc.WM_CLOSE, 0, 0)
            with app.context_menu() as items:
                self.assertIn(1300, items)
                app.command(playlistIndex=1, positionMs=12000, playback="paused")
                app.at_position(12)
            # Win32 delivers the selected WM_COMMAND after closing the popup.
            gui.SendMessage(app.main, wc.WM_COMMAND, 1300, 0)
            self.assertAlmostEqual(app.command()["positionMs"], 12000, delta=250)

    def test_previous_version_settings(self):
        if not PREVIOUS_EXE:
            self.skipTest("--previous-exe supplies the 1.0.1 executable")
        with self.player(exe=PREVIOUS_EXE) as prior:
            self.assertTrue(prior.command()["version"].startswith("1.0.1"))
            prior.command(volume=37, muted=True, speed=1.5, repeat=True)
        with self.player() as app:
            state = app.command()
            self.assertTrue(state["version"].startswith("1.0.2"))
            self.assertEqual((state["volume"], state["muted"], state["speed"], state["repeat"]),
                             (37, True, 1.5, True))
            app.open(self.mkv)
            self.assertEqual(self.history()["recentFiles"], [str(self.mkv)])

    def test_two_instances_share_history(self):
        with self.player("first.ini") as first, self.player("second.ini") as second:
            first.open(self.mkv)
            first.note(first.bookmarks(), "first")
            wait_for(lambda: self.history()["bookmarks"].get(str(self.mkv).lower()), "first bookmark")
            gui.PostMessage(first.window("NextVideoPlayer_BookmarkWnd"), wc.WM_CLOSE, 0, 0)
            second.open(self.mp4)
            second.note(second.bookmarks(), "second")
            wait_for(lambda: self.history()["bookmarks"].get(str(self.mp4).lower()), "second bookmark")
            gui.PostMessage(second.window("NextVideoPlayer_BookmarkWnd"), wc.WM_CLOSE, 0, 0)
            second.open(self.mkv, pos=7)
            dialogs = [first.bookmarks(), second.bookmarks()]
            for dialog, note in zip(dialogs, ("parallel A", "parallel B")):
                gui.SendMessage(gui.GetDlgItem(dialog, 2), wc.WM_SETTEXT, 0, note)
            with ThreadPoolExecutor(max_workers=2) as writers:
                saves = [writers.submit(click, dialog, 500, 131) for dialog in dialogs]
                for saved in saves:
                    saved.result()
            for dialog in dialogs:
                gui.PostMessage(dialog, wc.WM_CLOSE, 0, 0)
        history = self.history()
        self.assertCountEqual(history["recentFiles"], [str(self.mkv), str(self.mp4)])
        bookmarks = [item for items in history["bookmarks"].values() for item in items]
        self.assertCountEqual([item["note"] for item in bookmarks], ["first", "second", "parallel A", "parallel B"])
        self.assertEqual(len({item["id"] for item in bookmarks}), len(bookmarks))

    def test_close_owner_with_dialog_open(self):
        for command, window in ((240, "NextVideoPlayer_BookmarkWnd"), (233, "NextVideoPlayer_SettingsWnd")):
            with self.subTest(window=window), self.player() as app:
                app.open(self.mkv)
                app.menu_command(command)
                wait_for(lambda: app.window(window), window)
                # The player context closes the owner while the nested message loop is running.

    def test_recent_files_and_disabled_auto_bookmark(self):
        with self.player() as app:
            app.open(self.mkv)
            dialog = app.bookmarks()
            app.note(dialog, "keep this note")
            wait_for(lambda: self.history()["bookmarks"].get(str(self.mkv).lower()), "saved note")
            gui.PostMessage(dialog, wc.WM_CLOSE, 0, 0)
            app.open(self.mp4)
            self.assertIn(self.mkv.name, app.popup()[1001][0])
            app.menu_command(1001)
            def recent_ready():
                state = app.command()
                return state["file"] == str(self.mkv) and state["ready"]
            wait_for(recent_ready, "recent file playback")
            app.menu_command(242)
            wait_for(lambda: not self.history()["recentFiles"], "cleared recent list")
            self.assertTrue(self.history()["bookmarks"])
            app.menu_command(233)
            dialog = wait_for(lambda: app.window("NextVideoPlayer_SettingsWnd"), "settings")
            click(dialog, 168, 84)   # Playback tab
            click(dialog, 558, 329)  # Auto Bookmark
            click(dialog, 545, 453)
            wait_for(lambda: not app.window("NextVideoPlayer_SettingsWnd"), "settings to close")
        prior_positions = self.history()["resumePositions"]
        self.assertIn("ResumePlayback=0", (self.profile / "player.ini").read_text())
        with self.player() as app:
            app.open(self.mp4, pos=9)
            app.command(playback="stopped")
        self.assertEqual(self.history()["resumePositions"], prior_positions)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(add_help=False)
    parser.add_argument("--exe", type=Path, default=EXE)
    parser.add_argument("--ffmpeg", default=FFMPEG)
    parser.add_argument("--previous-exe", type=Path)
    options, tests = parser.parse_known_args()
    EXE, FFMPEG = options.exe.resolve(), options.ffmpeg
    PREVIOUS_EXE = options.previous_exe.resolve() if options.previous_exe else None
    unittest.main(argv=[sys.argv[0], *tests], verbosity=2)
