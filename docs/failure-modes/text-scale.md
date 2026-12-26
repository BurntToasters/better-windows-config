# Text scale failure modes

Scope: `src/Bwc.UI/Theme/BwcTextScale.cs` (the factor, the E2E override, and the change event),
`src/Bwc.UI/Theme/DenseMetrics.cs` (tree, list, header, and menu bar heights), `src/Bwc.UI/Console/Extended/ConsoleExtendedMetrics.cs`
(tab height), `src/Bwc.UI/Console/List/ConsoleListMetrics.cs` (list row and header heights of the Local Group Policy Editor
result list), `src/Bwc.UI/Dialogs/ClassicDialogMetrics.cs` and `src/Bwc.UI/Dialogs/ClassicDialog.cs` (dialog base units),
`src/Bwc.UI/Console/Shell/ConsoleShell.xaml.cs` (menu bar, 22 DIP), `src/Bwc.UI/Console/Shell/ConsoleStatusBar.cs` (status bar,
23 DIP), and `src/Bwc.UI/Hex/HexEditor.cs` (row, 16 DIP). The E2E test is `tests/Bwc.E2E/Theme/TextScaleTests.cs`.

## Fixed one-line heights

These heights hold one line of text that does not scale with the font size. They scale with the text scale only:
`round(oracle * textScale)`, rounded once, away from zero. At 1.0 each is the old value.

| Element | Value at 1.0 | Scaled by | Follows | E2E check |
| --- | --- | --- | --- | --- |
| Local Group Policy Editor menu bar (`ConsoleShell.MenuBarHeight`) | 22 DIP | factor | `DenseMetrics.Changed` through `ConsoleShell.ApplyMetrics` | `gpedit.menuBar` |
| Local Group Policy Editor status bar (`ConsoleStatusBar.BarHeight`) | 23 DIP | factor | `DenseMetrics.Changed` through `ConsoleStatusBar.ApplyMetrics` | `gpedit.statusBar` |
| Hex editor row (`HexEditor.RowHeight`) | 16 DIP | factor | `BwcTextScale.Changed` (subscribed in `Loaded`, rows rebuilt) | none at 1.5 |
| Registry Editor status bar | none | not applicable | not applicable | none |

Notes:
- The hex editor asks for 12 DIP text and XAML scales it with the Windows text size. The editor measures the character
  width again when the text size changes, so the columns follow the glyphs. The E2E factor does not scale XAML text, so
  no test shows this.
- The Registry Editor shell has no status bar (`ClassicWindowShell`, matching the oracle), so there is nothing to scale and
  no check. A status bar would need its own row here.
- `FindProgressDialog` has an 18 DIP height, but it is the drawn magnifier icon, not a text row. It is not scaled.

Detector for the rows above: the `gpedit.menuBar` and `gpedit.statusBar` checks in `TextScaleTests` (measured at 1.5 against
the default times 1.5, within 1 px). The hex row has no E2E check at 1.5; a layout check there is the known gap. A row that
stays at 16 DIP while the text grows is the failure: the glyphs clip.

The factor comes from `Windows.UI.ViewManagement.UISettings.TextScaleFactor` (the Windows "Text size" setting,
1.0 to 2.25). XAML text already grows with it, because `TextBlock.IsTextScaleFactorEnabled` defaults to true. The
fixed row heights and dialog units do not, so text clips at 150 percent and above. This package multiplies the layout
metrics by the factor. Font sizes handed to XAML stay unscaled, because XAML scales the glyphs itself.

Rule: `round(oracle * fontSize / 12 * factor)`, rounded away from zero once at the end, with a minimum of 1 DIP.
At factor 1.0 every metric equals the oracle value exactly.

Dialogs: the base units `BaseX` and `BaseY` are multiplied by the factor and rounded to whole pixels when the dialog
is created. An open classic dialog keeps its size until it is opened again.

## The factor is ignored

If `BwcTextScale.Factor` returns 1.0 while the system value is larger, no metric changes and rows clip at 150 percent.

Detector: `TextScale_E2EOnly_RegistryEditorHeightsAndFindFollowTheFactor` in `TextScaleTests` launches with `BWC_E2E_TEXT_SCALE=1.5`
and fails when the tree, list, and header heights are not the default times 1.5. The same test checks the Find
dialog client size. The default branch (no variable) reads the real system value, so on a machine with the setting at 100 percent it
checks the defaults.

## The factor is applied twice

If the factor is applied both to the font size and to the row heights, text and rows grow together twice. The row
heights are then 2.25 times the default at 1.5, not 1.5 times.

Detector: the row check in `TextScaleTests` (a double scale makes the 1.5 rows about 38 DIP for the tree, not 26). The
font size is not read back by any automated check. Read View > Font at factor 1.5 by hand: it must show 12.

## Metrics differ from the oracle at 1.0

If the formula changes its rounding or its operand order, the default heights can differ from the oracle by one
pixel. Existing oracle checks then fail, for example the header and tree checks in `ThemeTests` and the
`SmallDialogs_RectsMatchClassicMeasurements` dialog rectangle check.

Detector: the default branch of `TextScaleTests` (no variable) expects tree 17, list 18, header 20 DIP, and the
existing oracle checks run in the same E2E pass. The formula is `round(oracle * fontSize / 12 * factor)` with
`factor` set to 1.0, which is a multiplication by exactly 1.0 and does not change any double.

## The override is active in a ship build

`BWC_E2E_TEXT_SCALE` is read only inside `#if BWC_E2E`, so a ship build must not contain the string.

Detector: a manual search of the ship binaries for `BWC_E2E_TEXT_SCALE` (UTF-8 and UTF-16). The automated ship scan in
`scripts/flavor-metadata.js` checks only the `BWC_E2E_UPDATE_` prefix, so it does not cover this variable. This is a
known gap, not a passing check.

## An invalid override value is honored

Values that are not numbers (`abc`, empty), values outside 1.0 to 2.25 (`0.5`, `9`), and `NaN` or infinite values must
be ignored, so the factor stays 1.0.

Detector: `TextScale_E2EOnly_OutOfRangeValueIsIgnored` launches with `BWC_E2E_TEXT_SCALE=9` and expects the default tree,
list, and header heights. The other invalid forms (text, empty, `0.5`, `NaN`, infinity) are not launched by any test;
they are checked by reading `ParseE2EFactor`. That gap is known.

## The change event is raised on the wrong thread

`BwcTextScale.Changed` is raised when `UISettings.TextScaleFactorChanged` fires. The event can arrive on a thread
other than the UI thread. `DenseMetrics` then recomputes and raises its own `Changed`, which relayouts XAML, so that
must run on the UI thread.

Detector: code review of `BwcTextScale`, which marshals the event through the dispatcher queue as `BwcTheme` does. The
system change cannot be triggered from E2E, so this is not automated. Treat a cross-thread `XamlParseException` or
`InvalidOperationException` after changing the Windows setting as a failure.

## A classic dialog clips at 2.25

At 2.25 the base units grow by 2.25 times, so a dialog laid out from DLU values grows with them. A dialog that
keeps a fixed pixel size, or that caps its client size, still clips its controls.

Detector: manual. Open Find, Add to Favorites, and Remove Favorites at factor 2.25 and confirm every control is
inside the client area. Not automated.

## Row height rounding drift

The formula multiplies the factors in one expression and rounds once, at the end. Rounding the font scale and the
factor separately can give a one-pixel difference at some factors (for example 1.25 for the 17 DIP tree row).

Detector: the `TextScaleTests` expectations are computed with the one-step formula and a tolerance of one DIP. A
drift larger than one DIP fails the check.

## Dialog width is not exactly 1.5 times the default

The Find dialog is laid out in DLU, and a DLU becomes pixels through the integer base units. Scaling a base unit and
rounding it to whole pixels moves the dialog size by up to half a unit over the default unit. Measured at 144 DPI (MS
Shell Dlg 8 pt, average character width 9 px): the unit becomes 14 px at 1.5 (13.5 rounded away from zero), so the client
width is 924 px at 1.5, against 594 px at 1.0. A flat 1.5 would give 891 px. The height is exact here (240 and 360 px).
Windows quantizes its base units the same way, so the check expects the rounded-unit size, not a flat factor.

Detector: `registry.find.150` in `TextScaleTests`. It measures the base units with GDI in the test, not from the app, and
allows one DIP plus rounding. A width of 891 px (a flat 1.5) fails it, and a width of 924 px passes. A width that differs
from the rounded-unit model by more than the tolerance also fails.

## The E2E override scales layout only

`BWC_E2E_TEXT_SCALE` changes only `BwcTextScale.Factor`. It does not change the Windows setting, does not write the
registry, and does not change glyph growth. XAML text still follows the real setting. Glyph growth at the real setting
is checked by hand at 150, 200, and 225 percent.

## Menus, console tabs, and the Hub at the real 150 percent setting

The real setting grew the glyphs, and four sizes did not follow. Each now follows the factor, and each is checked at the
E2E override (no glyph growth happens there, so the checks cover the layout only).

| Element | Failure at 150 percent | Fix | E2E check |
| --- | --- | --- | --- |
| Menu item widths, all three apps (`ClassicMenuMetrics.BarItemWidthDip`) | Labels overlap ("File EditViewFavoriteHelp"). The width comes from GDI in the system menu font, which the text size does not change. | The measured text and its padding are multiplied by the factor. At 1.0 the result is unchanged. | `registry.menuBar.items` (each top-level item 1.5 times the default, within 1 px) |
| Menu item content button (`ClassicMenuMetrics.FitBarItemContent`) | Labels clipped at the top and the bottom. The shared template pins `ContentButton` to `BwcMenuBarHeight` (19 DIP) in `Themes/Dense.xaml`. | The button is set to Auto at each template load, so it fills the item. The item height already follows the factor. `Dense.xaml` is not edited. | none (visual at real 150 percent) |
| Hub menu bar (`MainWindow.Menus.cs`) | The bar kept its style height of 19 DIP, so the 29 DIP items overflowed it and the list top was covered. | The bar height is set from `DenseMetrics.MenuBarHeight`. | `hub.menuBar` (1.5 times the default, within 1 px) |
| Console tabs, Extended 69 and Standard 68 (`ConsoleExtendedMetrics`) | Labels truncated to "Extend..." and "Stand...". The widths were fixed and captured once. | Both widths are multiplied by the factor, rounded once, and each tab re-reads its width on `DenseMetrics.Changed`. | `gpedit.tab.extended`, `gpedit.tab.standard` |
| Hub list header (`MainWindow.xaml.cs`, height from `DenseMetrics.HeaderHeight`) | Header text clipped, and the window showed one of two rows. The header height was right, but the bar above it overlapped it (see the Hub menu bar row). | The header is named so UI Automation can measure it. Its height already scales. | `hub.header` (1.5 times the default, within 1 px) |
| Hub minimum window height (`MainWindow.xaml.cs` `MinimumHeight`, 160) | A fixed minimum did not grow with the text. | Multiplied by the factor, rounded once. | none (read in code) |

Not changed, with the reason:
- The Registry Editor shell has no status bar, so there is nothing to scale.

## Popup menus at a larger text size

Failure mode (until 0.4.2): the rows of a popup kept their height (35 px at 150 percent display scale, 22 DIP elsewhere)
while the text in them grew. At text size 225 percent the labels were cut at the top and the bottom. The width came from GDI
in the system menu font, which the text size does not change, so a long label ran into the accelerator text. A context menu
of the Registry Editor was not sized at all.

Rule: the row height is the height at 1.0 times the factor. In the width, only the text parts (the widest label and the
widest accelerator) are multiplied, because the insets around them are fixed in the item templates. At 1.0 both are
unchanged, so the comparison with the classic popups still holds.

The ways this can go wrong:

- The factor is applied to a height that was already multiplied (a popup is sized each time it opens). The height is always
  worked out from the measured value or the style value, never from the height the item has.
- The factor is applied to the insets too. The popup is then wider than its text needs. The width check uses the exact
  formula.
- A popup that is built once keeps the size of the old factor. Bar popups are sized when they open, so a change of the
  text size while the application runs is followed at the next open.
- A popup that grows above the height of the screen. It scrolls (see `menus.md`).

Detector: `registry.popup.rowHeight`, `registry.popup.width` and `registry.contextMenu.rowHeight` in `TextScaleTests` (1.5
against the default). A separator keeps its height, because it holds no text.

## Known gaps

- A dialog that is open when the factor changes keeps its size. The dialog caches its metrics at creation and its minimum
  size for the last DPI. Reopen the dialog to see the new size.
- The system change path (`TextScaleFactorChanged`) is not covered by E2E. Only the launch-time override is.
- The ship scan does not cover `BWC_E2E_TEXT_SCALE` (see above).
- The Hub sets its menu bar, list header, and rows when it starts (and its menu on rasterization change). A text size change
  while the Hub is open is not applied to its list until it restarts.
- The tab and menu checks at the real setting, where the glyphs grow too, are verified by eye, not by E2E.
