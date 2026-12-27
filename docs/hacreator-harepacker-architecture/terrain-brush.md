# Painting terrain

On the Tiles toolbar, select a tile set and click **Auto-Tile Brush**. Use an empty
layer or the layer's current set. Drag to paint, right-drag to erase and press Esc
to leave the tool. Each drag is one undo operation. Enable **Slopes** before
starting to round one-cell steps with matching diagonal neighbors.

The grid starts at world (0, 0) and uses 90 × 60 pixels times the set's magnification.
Fills, edge overlays and corners use separate native tile records. Only untouched
brush pieces on the current layer and platform participate. Hand-placed tiles,
moved pieces and tiles loaded from an IMG stay independent. Brush ownership lasts
for the current editor session and adds no properties to the saved map.

## Footholds

Enable **Auto-Generate Footholds** before starting the brush. Releasing the mouse
rebuilds the brush surfaces for this layer and platform as part of the same undo
step. Grouping a brush cell or anchor protects it from replacement. The tool
reads the walking path from the top, slope and wall sprites. It
connects the outside half of each upper corner and uses grid edges where a fill
has no border artwork. Existing independent lines take precedence on overlap.

**Bake Footholds from Tiles** includes manually placed and imported terrain on
the selected layer and locks the result. Use **Lock / Unlock** before hand-editing
generated points or to resume generation. Unlocking allows generated geometry to
be replaced. Saved lines reopen as ordinary editable footholds.

To verify, paint a four-column, three-row rectangle with GMS v95 `grassySoil`.
Check both walls and the connected top, then undo and redo the stroke. Bake,
move an endpoint, and paint with automatic generation off to verify the change
survives. Save a test map, reopen it and walk the top in the simulator.
Set `HACREATOR_TERRAIN_TEST_IMG_ROOT` to the GMS v95 export to include native
sprite, binary IMG, editor and runtime reader checks in the terrain tests.
