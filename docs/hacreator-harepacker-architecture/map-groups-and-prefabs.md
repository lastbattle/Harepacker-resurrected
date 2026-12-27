# Map groups and prefabs

## Organize a map

Select objects, tiles, NPCs, mobs, portals, reactors, chairs or foothold anchors. Choose **Hierarchy → Group selection** or right-click a selected canvas item and choose **Selection → Group selection**. Selecting a parent automatically includes its bound chairs and anchors. To nest folders, select existing groups and additional items using Ctrl, then group the selection again. A partial selection of an existing folder cannot be regrouped.

Click a group in **Hierarchy** to select its members. Drag a member on the canvas to move the group. Right-click the folder and use **Group** for exact pixel offsets, horizontal flipping, visibility, locking, renaming or ungrouping. Ctrl+F mirrors a complete root group. The mirror reverses connected foothold direction and flips sprites that support native flipping. Tiles and portals retain their native artwork orientation. Hidden or locked members are excluded from canvas picking and selection. Visibility affects the editor view only. Each folder edit, transform and placement is one undo step.

Saving a regular map writes `%LOCALAPPDATA%\HaCreator\Groups\<source hash>\<mapId>.meta.json`. The normalized source directory separates maps with identical IDs in different datasets. Each record stores the source key, map ID, group names, state and references to members by type, asset identity, coordinates, layer, platform and occurrence. External map edits or reordered identical items can invalidate those references. New maps need a regular map ID before the sidecar can persist. Game images contain only native items.

If the source, map ID or membership does not match, the editor warns and opens the map without applying the sidecar. It also warns instead of replacing an unreadable, previously unopened or externally changed sidecar. Check the file and reload the map before editing the groups again. To start over, preserve a copy of the old sidecar elsewhere and reopen the map without it.

## Reuse a selection

Click **Undock** in the Prefabs tab to float the library alongside the canvas. Click **Dock** in the floating window, click **Dock prefab library** in the tab, or close the floating window to restore the same panel. The tool window closes with the editor.

Choose **Selection → Save as Prefab...** on the canvas or **Save as Prefab...** in Hierarchy. The **Prefabs** tab opens the last library folder used during this session, initially `%LOCALAPPDATA%\HaCreator\Prefabs`. Choose a different folder to share files. Drag an entry onto an open map or drop a `.prefab.json` file from Explorer. The cursor marks the center of the selected item coordinates. Choose a layer first. Placement chooses the nearest compatible layer range, preserves layer spacing and rejects conflicting tilesets. Asset references resolve against the destination data source. Check portal names, destinations and scripts after placement because their original values are preserved.

### Version 1 file format

| Field | Meaning |
| --- | --- |
| `version` | Integer 1 |
| `items[]` | Each entry has `kind`, signed pixel offsets `dx` and `dy`, nullable `layerOffset`, nullable parent item index and `properties` from the native editor serialization form. Kinds are `obj`, `tile`, `anchor`, `chair`, `portal`, `reactor`, `npc` and `mob`. |
| `footholds[]` | Each edge references `start` and `end` anchor indices and optional `previous` and `next` override edge indices. Its properties include force, piece and movement restrictions. Only lines with both endpoints included are saved. |
| `groups[]` | Nested folders with name, hidden and locked flags, item indices and child folders. |
| `thumbnail` | Base64 PNG of the selection using editor sprites and foothold geometry. |

Indices are zero-based within the prefab. Construction uses explicit supported item types. All items, bindings and edges are prepared before insertion. Each drop gets fresh foothold numbers, and the existing map saver assigns final native IDs and connections. Undo detaches the graph as a unit so redo retains shared endpoints and bindings.

## Verification

Run `dotnet test UnitTest_MapSimulator/UnitTest_MapSimulator.csproj --filter FullyQualifiedName~PrefabTests`. The tests raise the WinForms drag and mouse events on the canvas with a real prefab file, zoom and scroll. They also write a temporary regular map through MapSaver, read the IMG bytes back, and check the reopened foothold chain, metadata and sidecar protection.

For a manual check, group a building with a roof chain and a door portal. Move it, mirror it and undo. Hide and lock the group, save the map and reopen it. Confirm the group state, then show and unlock it. Save the group as a prefab, switch maps, zoom and scroll, then drag the thumbnail onto a known location. Verify the door and roof move together, one undo removes the complete drop, and redo restores it. Save the destination map and inspect its native foothold links.
