# MapSimulator profiler and physics overlays

Press **F5** in a running field to show or hide debug drawing. With debug enabled, release a numeric keypad key to toggle a layer. The selection lasts for the session. Use Num Lock for numeric input.

| Keypad | Layer |
| --- | --- |
| 1 | Green footholds with the ID and previous, current and next IDs in chain order |
| 2 | Gold ladders and purple ropes with their upward grab boxes and centerlines |
| 3 | Cyan portal collision boxes with origin portal, destination map and portal, type and script |
| 4 | Mob details, orange patrol endpoints and red AI acquisition radius |
| 5 | Blue virtual camera bounds. Maps without VR use their full extent |
| 6 | Profiler HUD and sample collection |

The chart keeps 90 visible samples. Bars show frame time up to 50 ms, with yellow above 16.67 ms and red above 33.34 ms. Blue markers show FPS up to 120. Frame time includes all work and presentation pacing. Draw calls use the MonoGame device counter around the world pass, before the separate overlays and UI.

Animation and Spine counts cover visible map drawables, including backgrounds, scenery, mobs, NPCs, portals and reactors. The VRAM estimate counts each active sprite texture once at four bytes per base-level pixel. It excludes inactive frames, Spine atlases, character equipment, UI and render targets. Background copies count tiles intersecting the viewport. Estimated overdraw divides the sum of clipped background rectangle areas by viewport area, ignoring alpha and fragment rejection.

## Manual verification

1. Launch a field such as GMS v95 map 100000000. Press F5, check that the graph updates and compare world draws and background copies while moving.
2. Pan past sloped footholds, a ladder and a portal. Confirm each overlay stays on its world position during scrolling and screen shake. Compare the cyan label with the authored destination.
3. Check a moving mob. Its circle should follow its feet while the two orange patrol endpoints retain the live RX0 and RX1 coordinates. Pan to each camera boundary and check the VR labels.
4. Toggle each layer independently. Press keypad 6 twice to pause and resume sampling. Press F5 again and verify all debug graphics disappear.
5. For a full overhead comparison, capture equal-length warmed Release runs on the same map and camera path with F5 off in both the reference and modified builds. Compare median frame times with identical presentation settings. The hidden-path unit test measures the guard and allocation count only.

The opt-in `ProfilerSamplesOnlyVisibleFrames` graphics test uses the existing graphics lifecycle harness. Set `MAPLEGAME_GRAPHICS_TESTS=1` and point `MAPLEGAME_TEST_EXPORTS` at the parent of `gms_v95`. Set `MAPLEGAME_CONTENT_ROOT` to the built simulator Content directory if the client output is unavailable.
