# Verify reusable WPF components by their arranged layout

Accepted for the player slot in 0.3.0.

The PSD defines the design coordinates of a component. Each host chooses the space it
can offer. A player slot has a natural size of 683 × 121 device-independent units.
It scales uniformly to fit the available space, including when only the width is
specified. A host with extra space can center the slot. Reflow requires its own
design and layout contract.

Use the arranged WPF control in a separate offline tool. Identify meaningful parts
by stable automation IDs and measure their bounds relative to the component after
transforms. Normalize to design coordinates and compare with a reviewed JSON
snapshot for each state. Independently check fit, proportions and the avatar
overhang against PSD measurements. A snapshot omits the template tree, font names,
text metrics, colors and texture paths. Changes to these can still matter when
they move or hide a part.

Run the geometry and required resource checks with the ordinary test suite. Keep
PNG comparisons as an explicit visual review for artwork, typography and lighting.
Changes to a reviewed baseline require a deliberate file update. Keep the renderer,
test dependencies and baselines outside the player distribution, consistent with
[ADR 0007](0007-shared-diagnostics-workbench-and-fixed-player-controls.md).
