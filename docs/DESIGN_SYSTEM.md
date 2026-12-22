# Design system

Goal: a premium Windows engineering tool, not a crypto dashboard. Visual quality lives in hierarchy, typography, alignment, density, tables, empty states, transitions and restraint, not in effects bolted on at the end.

## Foundations
- **Base**: Windows 11 Fluent. Native title bar, subtle Mica on the window backdrop, Acrylic only on transient surfaces (flyouts, the command palette, dialogs).
- **Type**: Segoe UI Variable, with the fallback stack `Segoe UI, system-ui, sans-serif`. Tabular figures for every metric value.
- **Icons**: Segoe Fluent Icons. Custom glyphs only where the set has a gap.
- **Accent**: one restrained accent, the system accent by default. Status is carried by shape, label and position first; colour is secondary.
- **Radius**: 8 px on cards and dialogs, 4 px on controls, 0 on table cells and dense list rows. Do not round everything.
- **Elevation**: flat by default. One shadow step, for flyouts and dialogs only.
- **Density**: compact but breathable. Table rows 28 to 32 px, 4 px internal rhythm, 12 to 16 px page gutters.
- **Motion**: 90 to 150 ms, Fluent easing. Purpose only: navigation, expand and collapse, data arriving, selection, the palette. No long marketing animations. Respect "reduced motion".

## Colour tokens (both themes defined explicitly)

| Token | Light | Dark | Use |
|---|---|---|---|
| `bg.window` | Mica | Mica | window |
| `bg.layer` | #FBFBFB | #202020 | content cards |
| `bg.row.alt` | #00000005 | #FFFFFF08 | zebra striping |
| `text.primary` | #1A1A1A | #F3F3F3 | |
| `text.secondary` | #5C5C5C | #A0A0A0 | labels, units |
| `stroke.divider` | #00000010 | #FFFFFF14 | separators |
| `accent` | system | system | selection, focus, active nav |

## Dividers and spacing
Every separator is the same 1 px `stroke.divider` line the navigation pane draws above the version in its footer (`DividerStrokeColorDefaultBrush`). Styles in `App.xaml`:
- `PageHeaderStyle` / `PageHeaderGridStyle`: every page's title block, with 14 px under the subtitle and a rule beneath it.
- `CardDividerStyle`: under a card's header row, edge to edge across the card (cards with the default 18 px padding only).
- `RowDividerStyle`: between rows or groups inside a card (Settings rows, Tools shortcut groups), inset to the content.
- The navigation pane has the same separator between its groups (Monitor, Diagnose, Optimize, Configure, Clean & repair).

Spacing: 16 px between the blocks of a page (header, cards), 12 px between the rows of a list page's grid, 18 px card padding, 10 to 12 px between items inside a card.

## Labels
`Design.Chip(text, tone)` is the only small label beside a name: 11 px text, 4 px radius, a visible fill in both themes. Tones: Neutral (facts), Good, Caution, Bad, Info. Colour repeats what the word says, never replaces it. Facts that are not a state (a path, a publisher, a date) are plain muted text, not a label.

## Heat map
Resource cells get a background wash whose alpha rises with intensity; the numeric value is always shown.
- Below 20 percent: none. 20 to 50: heat 1. 50 to 80: heat 2. 80 to 95: heat 3. Above 95: heat 4.
- Hues: CPU blue, memory violet, disk amber, network teal, GPU green. All pass a 3:1 contrast ratio in both themes and in high contrast, where the wash is replaced by a left border rule.
- The CLI mirrors this: grey, then yellow, then orange, then red, alongside the value.

## Charts
- Y axis: fixed 0 to 100 for percentages, auto-scaled for bytes and rates with the unit in the axis label.
- History windows: the recent view holds the last 300 samples (10 min at the default 2 s sampling, shown on the toggle as "10 min"), and "1 hour" shows 10-second averages from TelemetryHub's BucketedRings. The choice is one app-wide setting (ChartRange) behind ChartToolbar, so every chart switches together. Older data is discarded.
- Under every big history chart, ChartToolbar: the session's min / average / peak (from SessionStats, with a Reset link) on the left and the range toggle on the right. A chart that has not filled up yet is drawn against its right edge (AreaChart.Slots) so the time axis means the same thing from the first minute. Set AreaChart.HoverValue and HoverAge so the pointer reads a sample off it.
- Values update in place. Gauges snap for moves under 3 points and only animate a visible jump, and never when Windows' "Animation effects" is off (Design.AnimationsEnabled): a dependent animation redraws the window every frame. Lists that refresh update their rows through ListSync (equal rows are left alone) instead of replacing ItemsSource, and long lists inside a scroller use ItemsRepeater so only visible rows exist.
- Sampling follows Settings (2 s by default). While the window is minimised or hidden the hub keeps sampling (more slowly with background throttling on) so history stays complete, but it does not raise Updated, so no page redraws for nobody.
- Sparklines in tables share the row's heat hue. No axis, no labels, hover for the value.

## States
- **Empty**: one line saying what would appear and the action to make it appear. Never a blank panel.
- **Loading**: skeleton rows matching the final layout for lists; an inline spinner of at most one line for actions.
- **Unavailable**: "Temperature data unavailable on this system", never a fake `0` and never a greyed-out fake gauge.
- **Error**: a plain sentence plus a "view technical details" disclosure holding the HRESULT or log reference.

## Console
The Repair page's output is a terminal, the one surface that ignores the theme: a dark card (#16171B, title bar #1E1F24) in both themes, Cascadia Mono / Consolas 12 px, lines never wrap. Its title bar holds the running tool, a status pill (Idle, Running, Succeeded, Warnings, Restart needed, Failed, Stopped) and the elapsed time; a 2 px progress bar under it is indeterminate until the tool prints a percentage (`ConsoleLines.TryParseProgress`). Lines are coloured by `ConsoleLines.Classify` and keep their own markers (✔ ✖ ■, "Error:"), so colour is never the only signal. It follows new output until the user scrolls up, and offers "Jump to latest" while paused.

## Accessibility
A full keyboard path for every action. Visible focus (a 2 px accent ring). Screen-reader names on all controls and chart summaries ("CPU 14 percent, trending up"). The high-contrast theme is honoured. No colour-only status. Text contrast at least 4.5:1, UI contrast at least 3:1.
