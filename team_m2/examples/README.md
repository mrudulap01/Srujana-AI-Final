# Examples

`centerline_spec_example/` is a runnable example of the Slicer-curve workflow:

    python tools/build_centerlines.py examples/centerline_spec_example/spec.json --out /tmp/centerlines.json

The curves were exported from the generic placeholder centerlines of the synthetic case, only to show the
file formats. `generic_ranges_mm` marks the first 40 mm of each ureter as "not visible = generic".
Replace the curves and spec with your own Slicer output for real data.
