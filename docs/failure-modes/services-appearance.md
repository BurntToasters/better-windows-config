# Services Properties appearance failure modes

Scope: visual verification of the four local Services Properties pages using the E2E fake SCM. Theme and text-scale
overrides apply only to launched E2E processes; the test does not change Windows personalization settings.

| Failure | Detection or containment |
| --- | --- |
| The Properties frame or a selected page ignores the requested Light or Dark palette. | Launch fresh E2E sessions with the existing `BWC_E2E_THEME` override, run the shared classic-dialog face and text-contrast checks on every page, and save a named image for manager review. |
| A page tab is selected but its content is blank, unreadable, or not the expected page. | Select each stable page tab, wait for its fixed page label, and require that label to have a non-empty UI Automation name before recording the visual check. |
| The frame buttons or page navigation are clipped at a page boundary. | For every capture, require all four page tabs and the visible OK, Cancel, and Apply buttons to be on-screen and within the sheet bounds. Capture the full foreground-owned sheet after the shared capture helper settles it. |
| The existing 1.5 text-scale layout clips labels or frame controls. | Launch an isolated Light E2E session with `BWC_E2E_TEXT_SCALE=1.5`; repeat the same four-page visibility, contrast, and capture checks without changing the machine text-size setting. |
| Empty Dependencies trees omit their classic placeholder row, or a native focus ring is mistaken for the permanent tree border. | Keep the focused image with one `<No Dependencies>` row in each tree, then move UIA focus to the safe Cancel button without invoking it. Require the sheet to remain foreground-owned and both trees to be unfocused, then save a second settled sheet image. The page-face histogram excludes the two known tree rectangles, while separate checks verify placeholder contrast, window-color interiors, and the one-DIP palette-shadow border on each side. |
| A disabled checkbox label becomes unreadable in Light or Dark mode. | Keep the checkbox semantically disabled, but apply subdued opacity to its glyph and mark rather than the whole control root. Leave the label on the theme-aware text brush and retain the existing pixel-contrast threshold. |
| Appearance checks accidentally interact with or mutate real services, or leave a dirty sheet open. | Seed one synthetic local service in the E2E fake, use no service commands or edit controls, assert the journal contains only local read operations, and always close an opened Properties sheet with Cancel. |
| Appearance inspection is coupled to a flaky physical context-menu click. | Select the seeded row and invoke its UI Automation row action after foregrounding Services. Keep physical double-click and context-menu input exclusively in the dedicated Properties route tests, which verify readiness before clicking. |

Acceptance: `ServicesAppearanceTests` records a full sheet image and contrast result for General, Log On, Recovery, and
Dependencies under Light, Dark, and Light with 1.5 text scale. The Dependencies contrast checks include the visible
placeholder text while the separate surface check continues to measure each tree's fill and border. Image IDs name the
variant and page so each result is reviewable from the E2E artifacts.
