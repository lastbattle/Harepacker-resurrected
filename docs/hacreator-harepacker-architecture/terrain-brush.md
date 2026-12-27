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
