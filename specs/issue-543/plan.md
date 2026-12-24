# Plan: Value axes as wide as their tick labels

Source: Issue #543
Tier: standard — the layout of every chart changes with its values (new sizing logic in `charts.js`), and no security control is touched.
Security areas touched: none

## Problem / root cause

`buildAxis` in `src/Vandox.Backend/wwwroot/js/charts.js` sets no `size`, so uPlot reserves its default 50 CSS pixels per value axis.
Tick mark and gap take 15 of them, which leaves 35 for the text. A longer label runs on into the space of the axis label and past the
edge of the canvas. `create` and `createStacked` use the same `buildAxis` and have no axis label as a reserve, so they cut labels
from five digits on.

## Verified facts

The probe is [axis-check.cjs](axis-check.cjs): it loads the module with `app.css` in headless Chromium and records the bounds of
every tick label drawn on the canvas.

| # | Claim | Evidence | Status |
| - | ----- | -------- | ------ |
| 1 | `/history` cuts large tick labels on both axes | probe on `main`: `1,600,000,000` and others leave the canvas at 360, 520 and 1100 px | confirmed |
| 2 | `createHistory` sets no axis size and no value format | `historyAxis` and `buildAxis` in `charts.js` | confirmed |
| 3 | The other charts are affected | probe on `main`: `create` cuts `14,000`, `createStacked` cuts `10,000`. The incident charts are in MiB (`IncidentsView.MemoryChartTitle`), so a server with 16 GiB reaches this. The processes, network and services views use `createHistory`. | confirmed |
| 4 | uPlot takes `axis.size` as a function, calls it with `null` labels at setup, and with the current labels on each layout | `uPlot.esm.js`: `axis.size(self, null, i, 0)` at setup, `axis.size(self, values, i, cycleNum)` in `axesCalc` | confirmed |
| 5 | The size follows new data and a resize | probe on a scratch copy with the fix: no cut label after `update` with larger values or after a resize across 480 px | confirmed |
| 6 | An exact fit is not enough | same probe without slack: one label cut by a fraction of a pixel at device pixel ratio 1.5; none with 2 px of slack | confirmed |
| 7 | The plot stays usable at 360 px | probe with the fix: plot 171 px wide or more for values around 2 billion, about 138 px for 34 trillion, no horizontal scrolling | confirmed |

## Acceptance criteria

- AC1: On a history chart, plain or stacked, every tick label of each drawn value axis lies inside the canvas in full, for values
  around 2 billion and 34 trillion, on the left and on the right axis.
- AC2: AC1 and AC3 also hold at a 360 px viewport, without horizontal scrolling of the page, and after a resize between 360 and 1100 px.
- AC3: The same holds for the charts of `create` and `createStacked`, for values around 16,384 and 2 billion, and after `update`
  brings larger values than the first draw.
- AC4: A chart with small values (around 5) keeps the plot width it has today.

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | manual: the orchestrator, standing in for the Product Manager, runs the probe on the stamped head | — |
| AC2 | manual: as AC1, rows marked AC2 | — |
| AC3 | manual: as AC1 | — |
| AC4 | manual: as AC1 | — |

Command: `node specs/issue-543/axis-check.cjs src/Vandox.Backend/wwwroot`. It passes with exit code 0 and `failed: 0` over 72 cases
(three widths, device pixel ratios 1, 1.5 and 2). On `main` it fails 63 of them. The nine that pass are the small-value history charts.

## Approach

All changes are in `charts.js`:

- A constant for the smallest axis size (50, today's width) and one for the slack (2).
- `valueAxisSize(plot, labels, axisIndex)`, module-private: returns the smallest size when `labels` is null or empty. Otherwise it
  measures each label with `plot.ctx.measureText` in the axis font (`plot.axes[axisIndex].font[0]`), divides the widest by
  `uPlot.pxRatio` (that font is scaled to device pixels), rounds up, adds `ticks.size`, `gap` and the slack, and returns at least the
  smallest size. The font is set between `ctx.save()` and `ctx.restore()`, because uPlot caches the font it set last.
- `buildValueAxis(colors)`, module-private: `buildAxis(colors)` plus `size: valueAxisSize`. `buildOptions` uses it for its second axis
  and `historyAxis` for both sides. The time axis keeps `buildAxis`.

Layout: tick labels keep their format (`2,500,000,000`); only the axis gets wider and the plot narrower. The 480 px rule for the right
axis stays.

The Dev runs the probe before handing back, and the *Image build check*, since a static web asset changes.

Early draft PR: no

## Options considered

1. **Size each value axis by its measured labels** (chosen): every label exact and complete, small values unchanged.
2. **Shortened labels** (`2.5G`): narrower, but ticks of a narrow range read the same, and no unit tells whether 1,000 or 1,024 applies.
3. **A larger fixed size**: takes width from every chart, above all at 360 px, and still cuts a longer number.
4. **Fix `createHistory` only**: leaves the same defect in the incident and template charts, which share the axis code.

## Affected projects and types

| Project | Type / file | Change |
| ------- | ----------- | ------ |
| `Vandox.Backend` | `wwwroot/js/charts.js` | value axes sized by their labels |

## Signatures (for the Dev's skeleton)

None: the exports of `charts.js` and all C# types stay as they are, so there is no skeleton.

## Test files

No new or changed test file; steps 4 and 5 have nothing to do. The existing `WebUiContentTests` (source rules of the own scripts) and
`ServeTests` keep passing unchanged.

Existing test code that calls a changed signature: none.

Files of the change no unit test can cover: `wwwroot/js/charts.js`, as the project has no JavaScript test runner (record 0098). It is
already excluded from the coverage measure (`sonar.coverage.exclusions`), so no setting changes.

## Areas

- `docs/areas/web-ui.md` (+45 words): *Charts*.
- `docs/areas/web-ui-history-view.md` (+15 words): *Scales and axes*.

## Documentation updates

Owner: the Dev.

- `docs/areas/web-ui.md`, *Charts*: a new bullet that a value axis of every chart is as wide as its longest tick label, at least
  50 CSS pixels, is measured again on new data and on a resize, and that numbers are written in full, never shortened.
- `docs/areas/web-ui-history-view.md`, *Scales and axes*: one sentence that the tick labels are always readable in full, with a link to *Charts*.
- `CHANGELOG.md`, *Unreleased*, *Fixed*: axis labels of large values are no longer cut off, in all charts of the web UI (issue #543).

`README.md` and `docs/ARCHITECTURE.md` name the axes but not their size: no change.

## Architecture check

No guarantee is touched.

## Security considerations

- [x] No limits on parsed input: the change measures labels uPlot formats from numbers.
- [x] Exceptions that reach a user-visible message: none.

## Decision records

- [0221](../../docs/decisions/0221-the-history-view-draws-every-metric-on-its-own-scale-with-two-axes-and-step-extremes-in-the-legend.md)
  extended in place (unreleased): the width of an axis, and why labels are not shortened.

## Out of scope / follow-ups

- Values far beyond any stored metric (around 1e31) leave no room for the plot on a narrow chart; the labels stay readable and
  nothing fails.
- #474 is closed by the same pull request; its result is posted and needs no work.

## Challenge notes

Plan challenge, issue #543. The plan holds up. I found one minor gap in the probe and nothing that needs a plan revision.

I applied the plan's approach to a scratch copy of `wwwroot`; no repository file was changed.

**Checked and confirmed**
- **Probe:** `axis-check.cjs` on the scratch fix gives `failed: 0` over 72 cases. On the unfixed tree it gives `failed: 63`, and the passes are the small-value history cases. Both match the plan.
- **uPlot behaviour** (`/home/user/Vandox/src/Vandox.Backend/wwwroot/lib/uplot/uPlot.esm.js`):
  - Line 3782 calls `axis.size` with `null` labels at setup, and line 4520 calls it with the current labels.
  - `setFontStyle` (3958-3962) caches the font, so the planned `save`/`restore` is needed.
  - `uPlot.pxRatio` is updated by a listener registered at module load (2830), before each plot's own listener (5973), so dividing by it is safe after a zoom change.
- **Extra runs:** no label was cut and the page did not scroll horizontally in any of these:
  - negative values around -2 billion on the unstacked charts
  - stacked charts at 34 trillion
  - repeated resizes 1100 / 360 / 1100 / 360 for all four chart kinds
  - device pixel ratio changes on a live chart
  - the legend under the pointer at 360 px, also with step extremes
- **Scope:** covering `create` and `createStacked` is justified. They share `buildAxis` and show the same defect on the unfixed tree. `IncidentPage.razor` and `LogTemplatesPage.razor` draw through them.
- **Tier and tests:** `standard` fits. Verification by probe is reasonable, because record 0098 rules out a JavaScript test runner and `ci.yml` line 141 already excludes `wwwroot/js/**` from coverage.

**Objections**
1. **minor: the probe does not exercise everything AC1 to AC3 claim.**
   - AC1 names stacked history charts at 34 trillion, but `cases` in `/home/user/Vandox/specs/issue-543/axis-check.cjs` has `stackedhist` only at 2e9.
   - AC2 extends AC3 to a resize between 360 and 1100 px, but for `create*` kinds the second step only calls `C.update`. The resize branch runs for history kinds only.
   - It is minor because I ran both missing cases against the scratch fix and they pass, so the design is not in doubt, only the recorded evidence.
   - Instruction: before the manual run on the stamped head, add a `stackedhist` case at 3.4e13. For `create` and `createStacked`, also resize the viewport between 360 and 1100 px after the update and check for cut labels and scrolling again. Then correct the case count and the count of failures on `main` in `plan.md`, *Tests per criterion*, from the new output. The acceptance criteria stay as written.
