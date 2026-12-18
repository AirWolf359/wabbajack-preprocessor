# Wabbajack Preprocessor

![CI](https://github.com/AirWolf359/wabbajack-preprocessor/actions/workflows/ci.yml/badge.svg)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A cleanup tool for [Wabbajack](https://www.wabbajack.org/) modlist authors.

As a modlist evolves over many revisions, its compiler settings file
(`*.compiler_settings`) gets cluttered: tag lists keep referencing mods that were
removed long ago, disabled mods silently drop out of the compiled list, and
generated content fails compilation because it can't be traced back to a download.
Wabbajack never cleans any of this up itself. This tool does.

![Wabbajack Preprocessor showing the Stale entries tab, with dead references grouped by tag list and count badges on each tab](docs/screenshot.png)

Point it at your `.compiler_settings` file and it cross-references the settings
with your Mod Organizer 2 instance — showing which profile is the default and
which additional profiles are included — then walks you through interactive
cleanup tabs, each holding exactly one kind of decision:

- **Stale entries** — dead references in the `NoMatchInclude` / `Include` /
  `Ignore` / `AlwaysEnabled` lists: entries pointing at files or folders that no
  longer exist, plus duplicates, grouped by list. Removing them never changes
  what gets compiled.
- **Redundant Always Enabled** — mods whose `AlwaysEnabled` tag currently does
  nothing because the mod is enabled in every selected profile that lists it.
  (Multi-profile aware: a mod disabled in even one selected profile keeps its
  tag unflagged, since the tag preserves that profile's disabled line.)
- **Disabled mods** — mods disabled in every selected profile, which Wabbajack
  would silently skip. Choose which ones to mark **Always Enabled** so they ship
  (still disabled) for users to opt into.
- **No download** — mods that will be compiled but can't be traced to any
  archive in your downloads folder. Each row shows the mod's current tag and
  lets you set it to **Include**, **No match include**, or untagged. Likely
  patch mods are flagged: files that also exist in downloaded mods are stored
  by Wabbajack as binary diffs, and config/text files are inlined
  automatically, so the row tells you whether a tag is actually needed and
  which files drive that.

A warnings tab also flags missing profiles, downloads missing their `.meta`
sidecar, and `.meta` files marked `unknownArchive=true`. If you open a modlist
that was *installed* by Wabbajack rather than the instance you compile from, a
banner says so, since its `Ignore` entries would otherwise all look stale.

### Changed files

A separate, manually started **Scan** compares every compiled mod with the
archives it was installed from, and lists files that were **modified** or
**added** since. The usual culprit is a mod rewriting its own config file
when you change a setting: Wabbajack ships that changed file to every user,
silently. Each finding says what Wabbajack will do with it (patch it, embed
it, or fail to find it), and you can:

- **Show differences** for text files, line by line against the original (if the
  archive holds several versions of the file, against the most similar one, and
  the window says so);
- **Open folder** to fix the file by hand (or reinstall the mod);
- **Mark as intentional**, which hides the finding until the file changes again.

The tab also lists **unpacked BSAs**: mods whose loose files are identical to
ones inside a `.bsa` in their archive, because someone extracted it (and often
deleted the near-empty plugin that loads it). Loose files override the same
files in any BSA whatever the load order, so this can be worth knowing when you
build on someone else's list. They aren't counted as changes, since Wabbajack
looks inside BSAs and matches them to the download. A file that was unpacked
and then edited is listed as modified, like any other. Fallout 4's `.ba2`
archives aren't read.

**BSAs that aren't loaded** are listed too: mods with a `.bsa` or `.ba2` whose
plugin is switched off in a profile you compile, so the game ignores the files
in it. Reinstalling a mod can cause this, because MO2 leaves a plugin off if
the mod didn't have it before. BSAs with no plugin of their own aren't listed,
since something else is meant to load them.

Mods with no source archive in the downloads folder can't be compared, so they
are listed by name at the bottom of the tab: their config files still ship, so
check those by hand. Files in MO2's `overwrite` folder are never scanned,
because Wabbajack always ignores that folder.

Every scan reads the mod list and install records fresh, so after updating a
mod in MO2 you can scan again without pressing Analyze first.

The tab only reports; it never edits mod files. The first scan reads every
archive and can take a while on a big list (about 20 minutes for a
1,700-mod list in testing); later scans reuse a cache and take seconds.
A single multi-gigabyte archive can take many minutes by itself; the progress
line shows which one is being read and how far along it is. You can cancel and
continue later, but an archive that was only partly read may start over.

## A supplement to Wabbajack, not a replacement

This tool deliberately does **only** pre-compilation cleanup. It does not
compile modlists, does not wrap or invoke the Wabbajack CLI, and never will —
that is a deliberate scope decision, not a missing feature. The Wabbajack team
builds and maintains the hard parts (compilation, downloaders, hosting,
validation), and this project exists to support that work, not to absorb its
interface. Run this tool to tidy your compiler settings, then compile in
Wabbajack itself as usual. Contributions that turn this into a compilation
front end will be declined.

Applying your choices rewrites the settings file **after saving a timestamped
backup next to it**. The writer reproduces Wabbajack's own JSON formatting
byte-for-byte, so untouched parts of the file never change.

## Usage

1. Grab the latest zip from
   [Releases](https://github.com/AirWolf359/wabbajack-preprocessor/releases) and
   extract it anywhere (self-contained; no .NET install needed), or build from
   source (below).
2. Launch `WabbajackPreprocessor.App.exe`. Browse to your
   `<modlist>.compiler_settings` file (normally in the root of your MO2
   instance), or pass its path as a command-line argument.
3. Click **Analyze**, review the tabs, make your choices.
4. Click **Apply changes**. A `.bak` copy of the previous settings file is
   written alongside before anything is saved.

For help inside the app, press **F1** or choose **Help → How to use**. Once a
file is loaded, it opens on the tab you're looking at, and it can stay open
while you work.

> **Note:** "no matching download" is a heuristic. Wabbajack itself matches files
> purely by hash, so a flagged mod may still compile fine if its files happen to
> match another archive. The tool tells you what deserves a look; the decision
> stays yours.

## Languages

The app follows your Windows display language and can be switched manually in
**Tools → Settings**. Available: English, Deutsch, Français, Polski, Русский,
Português (Brasil), Español, and 简体中文. The non-English translations are
machine-drafted; if you're a native speaker and spot something off, corrections
via PR or issue are very welcome (`src/WabbajackPreprocessor.App/Localization/`).
Wabbajack's own tag names (Include, No match include, Ignore, Always enabled)
deliberately stay in English in every language, since they mirror Wabbajack's
English-only UI.

## Files this app writes

| Location | What | Safe to delete? |
|---|---|---|
| Next to your settings file: `<name>.compiler_settings.<timestamp>.bak` | A backup made every time you click **Apply changes** (the settings file itself is only changed then) | Yes, once you no longer need the backup |
| `%APPDATA%\WabbajackPreprocessor\preferences.json` | Theme and language | Yes (settings reset to defaults) |
| `%APPDATA%\WabbajackPreprocessor\intentional-changes.json` | Changed files you marked as intentional | Yes (the marks are forgotten) |
| `%LOCALAPPDATA%\WabbajackPreprocessor\changed-files-cache.bin` | Scan cache: file fingerprints that make repeat scans fast; tens of MB on big lists | Yes (the next scan is slow again) |
| `%TEMP%\.net\WabbajackPreprocessor.App\` | Native libraries .NET unpacks from the single-file exe when it starts, one subfolder per version you've run (named after the exe, if you renamed it) | Yes, while the app is closed (recreated on the next start) |

**To remove the app**, choose **Tools → Remove app data…**. It lists
everything above that it finds on your computer and permanently deletes what
you leave ticked. Then close the app and delete its `.exe`. Two things need a
hand:

- The running app is still using its own `%TEMP%` folder, so delete that one
  after closing it; the window shows you the path.
- `.bak` backups start unticked. They are found next to the settings file you
  have open and those Wabbajack has compiled from; look for any others next to
  the settings file they belong to.

The app has no installer and writes nothing to the registry itself. Windows
may keep its own traces of any program you run (such as Prefetch or
recent-file entries), which the app doesn't touch. The app also *reads*
Wabbajack's own records in `%LOCALAPPDATA%\Wabbajack\saved_settings` (to spot
installed copies) but never writes there.

## Accessibility

The app supports Windows assistive technology via UI Automation: it works with
screen readers (Narrator, NVDA, JAWS), every control — including each row's
checkbox and tag dropdown — announces what it acts on, the whole UI is keyboard
navigable with visible focus, and status updates are announced as they happen.
Accessibility is a standing requirement for UI changes here; if you hit
something that doesn't work with your assistive setup, please open an issue.

## Building from source

Requires the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).

```
dotnet build          # build everything
dotnet test           # run the test suite
dotnet run --project src/WabbajackPreprocessor.App   # launch the GUI
```

## Project layout

| Path | Contents |
|---|---|
| `src/WabbajackPreprocessor.Core` | UI-free logic: settings JSON round-trip, MO2 parsers (`modlist.txt`, Qt-style INI), instance scanner, analyzer, updater |
| `src/WabbajackPreprocessor.App` | Avalonia GUI (MVVM) |
| `tests/WabbajackPreprocessor.Core.Tests` | xUnit tests, including an end-to-end run over a synthetic MO2 instance |
| `docs/wabbajack-formats.md` | Detailed reference for every file format involved, researched from the Wabbajack and MO2 source code |

The core library has no UI dependencies, so a command-line front end can be added
without touching the analysis logic.

## License

[MIT](LICENSE)
