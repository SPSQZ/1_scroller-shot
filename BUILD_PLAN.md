# ScreenPano build plan

## Goal

Build a Windows 11 desktop app that turns a user-selected screen region into one larger image as the user scrolls or pans the content beneath it. The app should infer movement from the captured images, remove overlap, and let the user preview and save the result.

## Recommended first release

Build a dependable first release while keeping the implementation and limits explicit:

- Select a rectangular capture region.
- Capture the initial view, then observe that region while the user scrolls or pans.
- Detect image movement and stitch overlapping views into a growing panorama.
- Support vertical, horizontal, and diagonal translation from the first release when image alignment is reliable.
- Show a preview, allow the user to finish or cancel, and save the result as PNG.
- Use Alt+Print Screen as the default launch shortcut and provide settings to change it.
- Keep all captured images local to the computer.

General-purpose stitching for maps, animated content, large perspective changes, and arbitrary non-translational movement remains a later enhancement. The first version should report when it cannot confidently align a frame instead of silently adding a visibly incorrect section.

## Proposed implementation approach

Use C#/.NET WPF with OpenCvSharp for the Windows 11 desktop app. This provides a native UI and direct Windows integration for screen capture, global shortcuts, DPI/display information, and file dialogs. Verify the installed toolchain and dependency packaging before scaffolding.

Keep the capture and stitching logic separate from the UI so the alignment algorithm can be tested against saved frame sequences. A likely structure is:

1. **Desktop shell** â€” app lifecycle, settings, global shortcut, selection overlay, preview, and save dialog.
2. **Capture service** â€” capture only the selected screen rectangle and handle display scaling and multi-monitor coordinates.
3. **Frame registration** â€” compare successive frames, estimate the actual X/Y content displacement, and provide an alignment-confidence score.
4. **Panorama canvas** â€” place each aligned frame into a bounded, expanding image canvas, blending or trimming overlap to avoid duplicate content.
5. **Session controller** â€” coordinate selecting, capturing, pausing, finishing, cancelling, and reporting alignment problems.

The exact framework and capture API should be chosen after checking the development environment and the desired distribution model. The initial implementation should favor correctness and a small dependency surface over advanced features.

## User flow

1. Launch ScreenPano with a shortcut or from the app.
2. Select the fixed screen region to capture.
3. Review the initial frame and begin the panorama session.
4. Scroll or pan the target content; ScreenPano samples the selected region and adds confidently aligned new content.
5. Finish the session, inspect the stitched image, and save it as PNG; or cancel and discard it.

The capture controls should remain usable without becoming part of the captured region. The app should make it clear when capture is active and when a frame cannot be aligned.

## Build phases

### Phase 1 â€” Verify the foundation

- [x] Inspect the available Windows/.NET tooling and choose the desktop UI framework and capture API.
- [x] Create the WPF app shell, select a primary-display region, and capture a still image.
- [ ] Verify coordinate handling at different display scales and with more than one monitor.

**Exit condition:** a selected rectangle is captured accurately and saved as a still image. The first implementation is primary-display-only; multi-monitor verification remains open.

### Phase 2 â€” Prove image registration

- [x] Build a testable frame-registration component using synthetic frames.
- [x] Estimate X/Y translation from image content rather than assuming scroll input equals pixel movement.
- [x] Reject unchanged-detail/low-confidence or excessively large movement cases.
- [x] Add tests for vertical, horizontal, diagonal, and no-movement cases.
- [ ] Extend tests to repeated patterns, real text/document screenshots, and mixed display scaling.

**Exit condition:** the component returns plausible displacement and confidence for representative real content, and rejects ambiguous pairs. Synthetic translation tests pass; real-content confidence still needs validation.

### Phase 3 â€” Make the 2D stitching MVP

- [x] Add a capture-session flow and periodic frame sampling.
- [x] Stitch translated overlapping frames in both axes, including diagonal movement.
- [x] Add finish/cancel controls, a preview, PNG export, and alignment-failure status.
- [x] Add settings for changing the launch shortcut, with Alt+Print Screen as the default.
- [ ] Manually validate end-to-end capture on representative Windows applications.

**Exit condition:** a user can capture representative content by scrolling or panning in either axis and save a readable, non-duplicated image. The implementation is ready for manual validation; end-to-end visual quality is not yet confirmed.

### Phase 4 â€” Harden and extend

- Test real applications and content types, including text, webpages, PDFs, spreadsheets, and graphics.
- Improve memory limits, large-image handling, capture performance, and recovery from temporarily obscured or changed content.

**Exit condition:** supported 2D movement works reliably across tested content without silently mis-stitching uncertain frames.

### Phase 5 â€” User testing and sign-off (required before packaging)

- Add capture sampling settings if needed.
- [x] Test the complete flow against the checklist below on the intended Windows 11 setup.
- [x] Record and fix reported issues, then repeat affected tests.
- [x] Review known limitations; user confirmed testing is complete.

**Exit condition:** the user confirms the required tests passed, or explicitly accepts remaining known limitations. Do not create an installer/package before this sign-off.

### Phase 6 â€” Polish and package

- Test startup, shortcut conflicts, display changes, save behavior, and installation on Windows 11.
- Document supported scenarios and known limitations.
- Produce the agreed Windows package/installer only after Phase 5 sign-off.

**Exit condition:** the portable self-contained Windows x64 ZIP is produced and its archive contents are verified. This does not include an installer.

### Phase 7 — Moving vs. static region segmentation & compositing

Real-world testing on complex app windows (e.g., Discord's channel list with a floating `NEW UNREADS` pill, and full Discord chat windows with fixed left server icons, top `# introductions` header, bottom `Message #introductions` input bar, and fixed right member list) revealed that ScreenPano needs to separate **what moves** from **what stays static**, and place each static section in its proper spot once instead of repeating it:

- [x] **Anchor-frame registration (fix slow-scroll loss):** Keep `_lastAcceptedFrame` anchored to the last placed keyframe in `MainWindow` instead of overwriting it on `0`-movement ticks, and hold small displacements (`< 14 px`) pending until movement grows or pauses so slow scrolls accumulate instead of being dropped.
- [x] **Automatic moving vs. static region detection:** Segment the captured viewport in `PanoramaBuilder` into a **moving inner region** (pixels/rows/columns that change across scroll steps) and **static surrounding/overlay regions** (top header, bottom bar/floating pill, left sidebar, right sidebar).
- [x] **Tile-based registration on moving pixels only:** Replace single global `Cv2.PhaseCorrelate` in `FrameRegistrar` with grid-masked active-region + overlapping-tile phase correlation and vote clustering so static sidebars, headers, and input bars voting `(0, 0)` cannot overpower or corrupt the scrolling pane's `(dx, dy)` vector.
- [x] **Full-resolution integer refinement:** Refine the coarse `(dx, dy)` estimate within a `±4 px` local window at full resolution on active moving pixels (`Cv2.MatchTemplate` with static-block masking) to eliminate 1 px seam lines across text and avatars.
- [x] **Correct spatial placement of static sections (zero duplication):**
  - **Top static elements** (headers, top-left icons) appear **once** at the very top of the output image (from the initial/topmost view).
  - **Bottom static elements & floating overlays** (`NEW UNREADS` pill, `Message #channel` input bar) appear **once** in the **lowest section** of the output image (from the final/bottommost view), while clean uncovered frames overwrite any earlier occurrences in the middle.
  - **Left & right static panels** (server icon rail, member list, scrollbars) never tile or duplicate down the expanded axis.
- [x] **Two static-handling options in UI / toolbar:**
  - **Keep static UI (pin edges)** (`StaticRegionMode.KeepStaticFrame`): Expand only the moving pane while keeping top header at the top, bottom bar/pill at the bottom, and left/right side panels anchored once without repeating.
  - **Moving area only (crop)** (`StaticRegionMode.MovingContentOnly`): Crop away static sidebars, headers, and footers and output only the expanded scrolling content (and allow switching live on the preview in `MainWindow` or during capture via `CaptureToolbarWindow`).
- [x] **Static-region regression tests:** Added unit tests in `ScreenPano.Tests/StaticRegionTests.cs` covering static sidebars/headers/input bars, floating bottom pills, small static animations, horizontal frozen-column chrome, and both static-handling modes.

**Exit condition:** scrolling a full app window with fixed top/bottom/left/right UI or floating overlays expands only the moving section, leaves top/side/bottom static elements in place without repeating them (or cleanly trims them in Moving Content Only mode), and produces seam-free alignment.

## Key technical risks and mitigations

- **Repeated or low-texture content can confuse image matching.** Require a confidence threshold, reject uncertain frames, and tell the user what happened.
- **Static UI elements (sticky headers, floating pills, sidebars, input bars, scrollbars) corrupt global matching and repeat in the panorama.** Segment the capture into moving vs. static regions: restrict tile-based registration to active moving pixels, overwrite interior floating overlays once uncovered, keep top/bottom static bars only at the outer top/bottom edges, never tile left/right side panels (or crop them cleanly in Moving Content Only mode).
- **Slow scrolling below the per-tick noise threshold gets dropped if the reference frame advances.** Anchor registration to the last placed keyframe rather than overwriting the reference frame when reported movement is zero.
- **Animated content, blinking cursors, video, and overlays change without scrolling.** Compare stable image features / require spatial consensus across tiles and avoid treating every changed frame as new panorama area.
- **DPI scaling and multiple displays can offset the selected rectangle.** Normalize screen coordinates and test mixed scaling and monitor layouts early.
- **Repeated patterns can produce a false alignment.** Use multiple matching signals, constrain plausible movement, and validate against a larger image region.
- **Very long sessions can consume substantial memory.** Define image-size/session limits and use a canvas/storage strategy that does not require repeatedly copying the entire panorama.
- **Global shortcuts may already be in use or handled by Windows.** Make the shortcut configurable and provide an in-app way to start capture.
- **Some windows may be protected or unavailable to screen capture.** Detect capture failures where possible and explain the limitation without claiming the feature is universally supported.

## Acceptance criteria for the MVP

- The user can select a screen rectangle and capture only that area.
- The capture interface does not appear in the captured frames.
- A sequence of overlapping vertical scroll frames produces one image with no obvious duplicated bands or missing overlap.
- No-motion frames do not grow the panorama.
- An uncertain or unsupported alignment is surfaced rather than silently stitched in the wrong place.
- The user can finish, cancel, preview, and save a PNG.
- Capture and output remain local; no network service is required.
- The basic flow works at common Windows display scales and on a multi-monitor setup.

## Confirmed decisions

- **Technology:** C#/.NET WPF with OpenCvSharp.
- **Platform:** Windows 11.
- **Movement:** vertical, horizontal, and diagonal stitching from the first release, subject to reliable alignment.
- **Launch shortcut:** Alt+Print Screen by default, plus a settings UI to configure it.
- **Distribution:** developer-run build first; installer/package deferred.

## Immediate next step

Standalone single-file Windows x64 executable produced at `artifacts\ScreenPano-win-x64-v1\ScreenPano.exe` (and zipped at `artifacts\ScreenPano-win-x64-v1.zip`) for public **v1.0.0** release. Ready to push source to GitHub and attach the `.exe` or `.zip` as a GitHub Release asset.

## Future ideas

- **Multi-part capture & combine:** Capture multiple separate scrolling regions/passes and combine them into one larger composite image.

## Manual testing gate before packaging

Test each item on the intended Windows 11 computer. Keep a pass/fail note; for failures, record the target app, movement direction/speed, and what the saved image looks like.

- **Capture flow:** start with Alt+Print Screen and from the app; select, cancel, finish, preview, and save a PNG. Confirm ScreenPano and the selection UI do not obscure the target during capture.
- **Input and shortcut:** verify mouse-wheel/trackpad scrolling and target focus during capture; test the configured shortcut and what happens when it is already occupied.
- **Movement and content:** test slow and fast vertical scrolling, horizontal and diagonal movement, and small movement. Include a webpage/article, PDF, code/terminal, spreadsheet/table, and a graphical canvas/map if relevant to your use.
- **Image quality:** inspect PNGs at full resolution for missed content, duplicated/missing bands, visible joins, jumps, and readable text. Include repeated patterns, fixed headers, animation, and temporarily obscured content where relevant.
- **Limits and stability:** test a long capture and large output; confirm rejected frames are clearly reported and the session can still be finished or cancelled.
- **Displays:** test the intended monitor setup, screen edges, and display scaling. Multi-monitor selection is not implemented yet, so this item cannot pass until that feature is added.

**Packaging gate:** complete. The user confirmed manual testing is done and selected a portable self-contained ZIP. The latest package includes the current app icon; its archive contents (app executable, .NET runtime, OpenCV native runtime, and quick-start README) and ZIP integrity were verified.

## Current implementation and known limits

- The app uses C#/.NET 9 WPF and OpenCvSharp, with a Windows global shortcut that defaults to Alt+Print Screen and can be changed in Settings.
- Capture selects a region on the primary display and samples it on a 50 ms timer (up to 20 frames per second; actual rate depends on capture/registration processing time). Frames are aligned against an anchored reference frame using static-masked tile phase correlation and full-resolution integer template refinement, and frames without confident overlap are omitted.
- ScreenPano hides its main window before showing the region selector and keeps it hidden during capture, so it is not dimmed or in the way of the selected target.
- A blue outline marks the capture region throughout the session. The outline sits outside the captured pixels, passes mouse input through to the target, and is excluded from screen capture. The selection overlay closes as soon as the region is selected. ScreenPano activates the target window beneath the selected region; the non-activating, resizable capture toolbar should leave mouse/keyboard input available. Click the target content after capture starts if it still needs focus, then scroll or pan.
- Finished frames are segmented into moving vs. static viewport sections and placed into a 2D panorama with 3-state priority compositing (clean moving pixels overwrite earlier floating overlays such as `NEW UNREADS`, while top/bottom/side static elements stay placed once without tiling in **Keep static UI** mode or are trimmed in **Moving area only** mode). Output is limited to 40 megapixels.
- The compact, resizable floating capture toolbar is positioned outside the selected rectangle and marked as excluded from capture. The selected region must leave enough room for it; choose a smaller region if the app says there is not enough space.
- The user confirmed manual testing is complete. Remaining out-of-scope work includes multi-monitor selection, robust global position reconciliation for zoom/loop movement, and an installer. The portable Windows x64 ZIP is ready for use/testing.
