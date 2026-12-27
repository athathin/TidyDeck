# Changelog

What changed in each version of TidyDeck. The newest version is always on the
[releases page](https://github.com/athathin/TidyDeck/releases/latest), and TidyDeck installs it by itself (Settings › System).

## 0.3.7 (27 Dec 2026)

New:
- Folders and "Show in folder" open in the program you use for folders, if that isn't File Explorer.
- `TidyDeck.exe --toggle` hides or shows what is on the desktop, like a double-click on it, for shortcuts and other programs.

Fixed:
- A settings or data file that another program holds open for a moment no longer makes TidyDeck start empty, and a damaged one is kept as a copy.
- Files on a drive without a Recycle Bin are no longer deleted for good without asking.

## 0.3.5 (24 Dec 2026)

Security:
- Updates are only installed when they carry the developer's signature. A file that somebody else puts on TidyDeck's GitHub page is never
  installed; Settings › System then says so.

## 0.3.4 (23 Dec 2026)

New:
- Settings › System › Shortcuts: switches that put TidyDeck on the desktop and in the Start menu, or take it away again.

## 0.3.3 (22 Dec 2026)

Fixed:
- An update whose download stalls no longer keeps TidyDeck from opening: after 30 seconds without any data it gives up, TidyDeck starts
  as it is, and the update is tried again later.

## 0.3.2 (19 Dec 2026)

Fixed:
- The Settings window is now a normal window: it has its own taskbar button, other windows can go in front of it,
  and minimizing it sends it to the taskbar instead of a small bar at the bottom of the screen. It still opens
  over TidyDeck's window and closes with it.

## 0.3.1 (19 Dec 2026)

Changed:
- A new theme shows at once, no restart needed: the windows, the title bars and the tray menu change as soon as you pick
  it, and Follow Windows follows Windows as it changes.

## 0.3.0 (13 Dec 2026)

New:
- A light theme. Settings › Appearance picks Dark, Light or Follow Windows; the new look comes with the next start
  (Restart now does it at once). The title bar and the tray menu follow it too.
- Settings are a window of their own, laid out like GameDeck's: sections on the left (General, Boxes, Auto-sort and Clean up),
  then Appearance, System and Support, the same in every Deck app.
- Uninstall in Settings › System. With AppDeck installed it does it (and keeps its list right); without it, TidyDeck removes
  itself: its shortcuts and start-up entry go, and its folder (and, if you tick it, its data) go to the Recycle Bin.
- Settings › Support: Donate with PayPal, the GitHub page, and Report a problem.

## 0.2.1 (13 Dec 2026)

Bug fixes:
- Updates and release notes work even when GitHub's limit is reached. GitHub answers the Deck apps' questions only 60
  times an hour per PC, for all of them together; after that TidyDeck said "GitHub couldn't be reached" and the release notes
  couldn't be read. It now reads the newest version from GitHub's release page and the notes from the changelog, which
  have no such limit.
- No more build warnings from the tray menu code.

## 0.2.0 (13 Dec 2026)

New:
- **Arrange icons by kind** (tray menu, and on the Boxes page): tidies the desktop without boxes. The icons line up
  from the top left of the main screen in columns by what they are: This PC and the Recycle Bin, then folders, apps
  and shortcuts, documents, pictures, videos and music, archives, and other files, each kind starting a column of its
  own and sorted by name. Nothing is moved to another folder, only the icons' places change, and they keep clear of
  your boxes. Undo puts every icon back where it was.

## 0.1.3 (13 Dec 2026)

Bug fixes:
- The tray menu's Undo line is always there now (greyed out when there's nothing to undo) instead of leaving an empty row.
- The tray menu's highlight lines up with the menu: the same gap on both sides, like the separator lines.

## 0.1.2 (13 Dec 2026)

Bug fixes:
- The tray menu no longer has an empty row at the bottom: it left room for the Undo line even when there was nothing to undo.

## 0.1.1 (13 Dec 2026)

Bug fixes:
- The release notes window shows its ✕ (close) button properly again: it was cut down to a "›".

## 0.1.0 (13 Dec 2026)

The first release on GitHub. Version numbers start again from 0.1.0 here.

New:
- **Updates**: TidyDeck installs new versions from GitHub by itself, when it starts and once a day while it waits in
  the tray (Settings › Updates, on by default). Check now, any time, from the same card.
- **Release notes** after each update: what changed, as updates and bug fixes, with a link to report a bug, request a
  feature, or share a thought. Settings › Updates shows them again, or turns them off.
