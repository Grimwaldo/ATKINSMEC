# Test harnesses

None of these needs Revit. Each is a small console (or WPF/WinForms)
program that compiles the add-in's **Revit-free** source files directly -
`..\..\ATKINSMEC\...` in its `.csproj` - and checks them. A few MIRROR
add-in logic by hand instead; those are marked below, and have to be kept
in step by hand when the add-in changes.

Run every current one:

```
powershell -NoProfile -ExecutionPolicy Bypass -File tests\run-all.ps1
```

or some of them by name: `... tests\run-all.ps1 officetest esptest`.

## Where they came from

Until 2026-10-06 these lived in the Claude session scratchpad under
`%LocalAppData%\Temp`, which Windows cleans. By the time they were moved
here several had lost their source entirely. Those were **rebuilt from the
session transcripts**, which record every file write and edit: the writes
and edits were replayed in order, then the scripted edits that the replay
cannot see were run again on copies. What could not be brought fully up to
date is listed under **Stale** below.

Inputs that used to be read from Downloads and the Desktop are in `data\`,
and harnesses find files from the repository root (`Shared\RepoPath.cs`),
so they run from any clone.

## Current - run by `run-all.ps1`

| Harness | What it checks | Compiles |
|---|---|---|
| `officetest` | AUTOVENT export from the office workbook, read back through the real importer and calculated by EPPlus (427 checks) | VENTOFFICE, VENTROWS, VENTSHEET, VENTTEMPLATE |
| `ventleveltest` | Rooms onto this model's storeys; `Floors`; apartments verified on this model's levels | VENTLEVELMAP, VENTAPARTMENTMAP |
| `ventsettingstest` | Fresh/extract fallback, endcap reach, the WC/urinal name rule, the AUTOVENT settings file, the linked-models search | VENTSETTINGS, VENTSAVED, VENTLINKFILTER |
| `levelrowtest` | AUTOVENT's ticks - a level's following its rooms, choices outliving a rebuild - and the search (hides only; what it finds a room by) | VENTLEVELROWS |
| `ventfcutest` | Splitting a room's air between endcaps - conservation | VENTFCUCHECK |
| `toggletest` | WPF's click on a third-state tick, through the real `OnClick` | (WPF only) |
| `arrangeflowtest` | AUTOVENT's Levels and rooms: the airflows (the sheet's merges adopted unless across containers, an endcap's air read back as the sheet's, a group's value written once) and the real window off-screen - grouped cells, Sheet / Model, what Write to terminals hands over; the ticks (a box on picked rows, containers, a part-ticked level), the search, a closed level, Show in plan, every change handed to the main window at once | VENTFLOWS, VENTFCUCHECK, VENTARRANGE, VENTROOMSWINDOW, VENTLEVELROWS |
| `fixturedialogtest` | AUTOVENT's Fixtures dialog, shown off-screen and worked through WPF: one row per model, picks in both lists (a tick, Space, Ctrl+A), the families search, what OK stores | VENTFIXTUREDIALOG, VENTSETTINGS, VENTLINKFILTER |
| `insulatortest` | INSULATOR: DUCT INSULATION's own rules file read unchanged (its one-type legacy line folded in, accessories on with no line), pipe rules in a file of their own (accessories off until ticked), what an element is insulated for; the real window off-screen - two tabs, a row per system type plus saved ones greyed, a wrong row refused on its own tab, what Save writes, a model with no pipe insulation types leaving the pipe ticks as saved. `insulatortest preview <folder> [1.5]` renders both tabs | INSULATIONSETTINGS, INSULATIONForm, FORMSIZE |
| `esptest` | DUCT ESP friction, index runs, joints between models, settings file | ESPAIR, ESPNET, ESPSETTINGS |
| `equiptest` | Where an equipment resize stops; line direction; connectors matched; pipe accessories - where a new size spreads (headers both ways, reducers, lines of two sizes); the 3D window's model - types per item, shapes, camera | EQUIPSTOP, EQUIPREACH, EQUIPPIPEPLAN, EQUIPSCENE |
| `chwjointtest` | CHW pipe to fan coil: system match, connector choice, how a pipe is brought (55 of the 64 checks it once had) | QACHWALIGN |
| `chwsizetest` | The built-in ASHRAE sizing table against the office workbook, and its round trip | CHWSIZESHEET |
| `chwtreetest` | CHW VOLUME's model list: each placement under the open model, nested links under their placement, a model placed again a repeat, the parent placement by nearest origin; the search shows what it finds with every row above it | CHWTREE, VENTLINKFILTER |
| `roomtagtest` | ROOM TAGS: a dependent reads its primary's tags and tags go there, a room missing in a plan and its dependents tagged once, a model placed twice is two rooms, a second run places nothing, sheet numbers as read, what is remembered; duplicates - one tag per room left in every plan on a sheet (a room tagged in two dependents' areas keeps both), pinned kept, one type or any; the real window off-screen - the links search (ticks stand while hidden), the check, plan ticks and the sheets search, what Tag missing and Remove duplicates hand over, the model read again. `roomtagtest preview <folder> [1.5]` renders it | TAGPLAN, TAGForm, VENTLINKFILTER |
| `tagclashtest` | SHEET QA's Tags checker: how far two boxes overlap - turned ones by their own edges, not the boxes round them; a text note's box from its top edge and alignment; Revit's model-square box round a tag turned back to the view (plain, turned plan, turned tag, section, 3D, a box with depth, a loose box), rough near 45 degrees and never smaller than the tag; the tolerance; two tags of one element; the sweep against every pair (20 x 300 boxes) | QATAGCLASH |
| `sheettest` | The FCU schedule reader against `data\FCU_Schedule.xlsx` | FCUSHEET |
| `nwcsettingstest` | NWC BATCH settings round trip (18 of the 38 checks it once had) | NWCSETTINGS, WORKSETPICK |
| `synctest` | AUTOSYNC reachability probes, timed, and its settings | SYNCNET, SYNCSETTINGS |
| `aligntest` | ALIGN TERMINALS matching: plan distance only, nearest first, each target once, family/type filters, ties settled by id, the grid against brute force (6,000 probes, negative regions) and the cell key across 4000 x 4000 cells. Rewritten 2026-10-06 - the old one was lost | ALIGNMATCH |
| `fittingtest` | Which fitting a replaced CHW fitting needs (elbow / union / reducer, Revit's 2-degree line), a tee's branch, a cross's pairs | QACHWSHAPE |
| `roomtest` | Making room for bigger CHW fittings: the shortfall, the leg / branch / tee routes, rings, equipment, caps - **mirror** of QACHWROOM, which walks Revit connectors and cannot be compiled in. Brought back in step 2026-10-06 | (mirror) |
| `runtest` | CHW run grouping - **mirror** of QACHWRUNS | (mirror) |
| `ducttest` | Duct spatial index and meeting ends - **mirror** of QADUCTS | (mirror) |
| `icontest` | The twenty-two ribbon icons decode out of the BUILT 2025 DLL - build the add-in first | (reads the DLL) |
| `geomtest` | SPRINKLERS' layout: spacing and area per head within the hazard, every head inside and clear of walls and columns, a turned and negative-coordinate room laid out the same, minimum spacing, a column or a squeeze on a grid point (the head moved just off it, on its line), walls counted only on the room's own storey, an irregular room with angled and stepped walls (Live/Work Unit 205, traced from a screenshot), L-shaped, tiny and impossible rooms | SPRINKLERLAYOUT, SPRINKLERRULES - against stand-ins for the Revit types they name (`RevitStub.cs`) |
| `sprinklerruletest` | SPRINKLERS' rooms listed unchecked by rules: ELEC / IDF rooms by default (never ELEVATOR, SELECT), contains / equals, name or number, which rule is named, the ticks when the rules change, the rules file (none saved = built in, all removed = none, Reset); the linked models listed once with all their placements; ID rooms in ARCH rooms (`SPRINKLERID`): which models are interior, the 95 % cover, the finished floor (ID finish, ARCH finish, room floor), the ceiling (ID first, lowest underside), a ceiling's outline at a point (an L, a hole, a slope, box only), the keyword file; a rule's action (uncheck / sidewall, saved, an old file); sidewall heads (`SPRINKLERSIDEWALL`): NFPA limits (light, combustible, ordinary only if listed, extra never, typed), a corridor's row, the other wall, sliding off a door, glass and separation lines, 100 mm from the end wall, both walls staggered, too deep, an L-shape, a turned room, settings per type | SPRINKLERUNCHECK, SPRINKLERID, SPRINKLERSIDEWALL |
| `flowtagtest` | SHEET QA's flowrate check: whether a tag on an element with no flow SHOWS a flow - its text (a flow unit, a zero on its own; never a size, a level, an elevation or a zero in mm), the other tags of its type reading their own flow (glued labels, other units, a size that happens to equal the flow), what is reported (the user's "500x400 EAD FA/TB" riser tag is not) | QAFLOWTEXT |

## Previews - run by hand, then LOOK at the PNGs

| Harness | What it renders |
|---|---|
| `ventpreview` | The real AUTOVENT XAML with a stub code-behind, at 1x and 1.5x. `ventpreview.exe <folder>`; with `tutorial` it also writes the control positions the tutorial video uses |
| `esppreview` | The DUCT ESP window on a network built through the real ESPNET, at 1x and 1.5x |
| `equipviewpreview` | The EQUIPMENT CHANGER 3D window (EQUIPVIEW) on made-up pipework: as it opens, a type chosen for both valves, one valve its own type, laptop-sized. `equipviewpreview <folder> [1.5]`; no arguments = the window, to try with the mouse |
| `video\` | The AUTOVENT tutorial: `make_video.py` (storyboard and frames), `music.py` (composed soundtrack), `mp4enc` (Media Foundation encoder and checker) |
| `aptprobe` | Not a test - prints the apartment pattern out of the office workbook |
| `anchorsim.py` | Applies WinForms' anchor arithmetic to every designer and reports controls that end up on top of each other |

## Stale - kept, not run

Recovered at an older version and out of step with the add-in. A failure
in one of these says nothing about the add-in.

None at present. `nwcpreview` was here until 2026-10-07 - it predated the
worksets picker and did not build; it now renders all the NWC BATCH
windows again, the picker with a renamed and a missing workset.

`geomtest` was here until 2026-10-06 - a copy of the layout that printed a
head and asserted nothing; it now tests the real code (above).
`roomtest` and `fittingtest` were here until 2026-10-06. `fittingtest` now
compiles the real rules (QACHWSHAPE, moved out of QACHWFITTINGS); its one
failing check had been written against an older, tighter "straight" and
was rewritten for Revit's 2-degree line. `roomtest` is still a mirror -
QACHWROOM walks Revit's connectors - but was brought back in step with six
fixes it predated, and its models given the equipment ends CLAUDE.md says
they need.
