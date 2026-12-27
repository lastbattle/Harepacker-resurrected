# UI Layout Editor

Choose **Editors → UI Layout Editor**. The compact Editors menu groups all seven workspaces so the preview controls stay visible. The Map and Tools shortcuts still work. Hover over a shortened map name for its full title.

The editor loads `UIWindow2.img` automatically when available, otherwise the first image in the current data source. Selecting another IMG loads it immediately. If you cancel the save prompt or the new image cannot be loaded, the selector returns to your current image. Choose a top-level window or dialog by name. The tree includes canvas nodes, button states and groups containing bounds. Use the tree to reach layers that overlap.

## Layer visibility

Each window starts with all layers visible. Uncheck a layer to reveal and select artwork underneath it. A group checkbox controls its entire branch. A dash means only some children are visible. A button has one checkbox for all its states and animation frames.

Click **Solo** to isolate the selected layer or group. You can also click **Hide all** and check one or more layers. **Show all** restores the whole window. Hidden layers keep their positions and any edits, but cannot be dragged or edited until shown again. Visibility is remembered separately for each dialog while the image is open, including across state, zoom and frame changes. It does not affect undo, saved image data or the next time the image opens.

## Suggested layouts

**Layout** starts at **All layers**. Choose a panel by name and size to isolate its frame, positioned overlays, buttons and tab faces. **Active tab** switches the selected tab without stacking both faces. Changing a checkbox makes the selection custom. Click artwork to reveal the matching row in the tree. The inspector shows the top-left X and Y relative to the preview frame, pixel dimensions and the native z value when present.

Examples from GMS v188 Tespia `UIWindow2.img` illustrate the mapping.

| Window | Layout choices | How the preview is assembled |
| --- | --- | --- |
| Item | Standard 172 × 335, production 172 × 335, Full 594 × 363 | Each background family has numbered overlays. The standard second layer starts at (6, 23). Paired controls such as BtUpgrade3 and BtUpgrade4 belong to compact and full views respectively. |
| Equip | character, pet, dragon and other panels | Each child with its own frame is a separate layout. The Kanna variant substitutes backgrnd3_Kanna while retaining the common base and second layer. |
| Quest | list, quest_info, icon_info | The list pairs tab faces by index. The active face comes from enabled, the others from disabled. Each uses its own origin. |

These are inferred previews. A frame named `backgrnd` identifies a panel. Numbered parts with authored offsets stack in native z order, followed by controls. Equal z values keep file order. The editor chooses the first positioned button at each shared location. It leaves unplaced sprites, templates, extra states and controls positioned by client code available in **All layers**. It never writes inferred positions. Legacy layouts with many zero origins can look sparse. The runtime references are [inventory loading](../../MapleGame.Runtime/Simulator/Loaders/UIWindowLoader.Inventory.cs), [tab construction](../../MapleGame.Runtime/Simulator/Loaders/UIWindowLoader.cs) and [inventory view switching](../../MapleGame.Runtime/Simulator/UI/Windows/InventoryUIBigBang.cs).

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
