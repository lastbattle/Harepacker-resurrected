# UI Layout Editor

Choose **Editors → UI Layout Editor**. The compact Editors menu groups all seven workspaces so the preview controls stay visible. The Map and Tools shortcuts still work. Hover over a shortened map name for its full title.

The image list comes from the current HaCreator data source. Select an IMG, click **Open**, then choose a top-level window or dialog. The tree includes canvas nodes, button states and groups containing bounds. Use the tree to reach layers that overlap.

## Layer visibility

Each window starts with all layers visible. Uncheck a layer to reveal and select artwork underneath it. A group checkbox controls its entire branch. A dash means only some children are visible. A button has one checkbox for all its states and animation frames.

Click **Hide all** above the tree and check one layer to work on it alone. **Show all** restores the whole window. Hidden layers keep their positions and any edits, but cannot be dragged or edited until shown again. Visibility is remembered separately for each dialog while the image is open, including across state, zoom and frame changes. It does not affect undo, saved image data or the next time the image opens.

## Editing

- Drag a canvas or button, or click it and use the arrow keys. Shift moves ten pixels at a time. Escape cancels a drag. Enter an exact native origin and click **Apply** for numeric placement.
- The preview positions each canvas at the frame's top-left anchor minus its native origin. Moving artwork to the right decreases origin X. The cyan outline and guides mark the selected artwork. Drag the amber handles to adjust existing `lt` and `rb` corners independently. These coordinates may have separate meaning in the client, so moving artwork leaves them alone.
- Switch **State** between Normal, Hover (`mouseOver`), Pressed and Disabled. The preview uses the first canvas of a state and falls back to normal when a state is absent. Moving a button translates all its locally owned state frames by the same amount. Shared UOL aliases are read-only.
- **Frame** previews 800 × 600, 1024 × 768, 1366 × 768 or 1920 × 1080. Zoom and frame changes leave the asset unchanged. The preview shows asset coordinates and layer order with buttons on top. Client scripts can choose different layers, anchors or runtime positions.
- Ctrl+Z and Ctrl+Y undo and redo one gesture at a time. Ctrl+S saves the open image. Opening another image or closing prompts for unsaved changes.

## Persistence

The layout document stages vector changes separately from the shared image. It uses HaCreator's value-change undo actions and restores the previous vectors on failed persistence. IMG mode reads the selected file into memory to avoid holding a file handle across atomic replacement on Windows. PNG decoding remains lazy. Switching or closing releases private IMG readers. After a successful save the shared image cache retains the reader for future previews. A changed file timestamp blocks overwriting an external edit. Save uses the active data source under HaCreator's runtime write lease. WZ mode marks the image for the usual repack workflow. No layout metadata is written.

## Verification

Use a writable copy of an IMG export. Open `UIWindow2.img`, choose a dialog containing a button, drag it, cycle through the preview states and change frame size. Check that undo and redo preserve relative offsets. Select a node with both bounds, move one handle and undo. Hide all, check a single layer and switch to another dialog and back. Verify that the same layer is isolated. Save and reopen the image to verify placement with all layers shown. Repeat a move and discard it on close.

Set `HACREATOR_UI_TEST_IMG_ROOT` to an export containing `manifest.json` and `UI/UIWindow2.img`, then run `dotnet test UnitTest_AnimationEditor/UnitTest_AnimationEditor.csproj --filter FullyQualifiedName~UiLayoutDocumentTests`. The integration test copies the fixture into a temporary directory, previews states in WPF, routes a mouse drag through the button artwork, clicks Undo, Redo and Save, then verifies all local frame origins after reopening through the IMG data source. Separate tests cover bounds-handle drags and image ownership on switch and close.
