# Sprocket chains

Chains stay physically planar. The whole plane can have any world orientation, and individual sprockets can face either way. Skew shafts, offset planes, twisted chains and crossed belts are outside this routing model. Normal and high-strength chain sizes cannot be mixed. Uniform positive scaling retains the existing visual scaling behavior.

## Routing controls

Select the sprockets and press **C** (the rebindable **Chain Selected Sprockets** action) for a quick outer loop. Selection order has no effect. Press the action again on the same endpoint set to remove the chain, including a chain whose endpoints have since moved into an invalid layout.

For an inner idler or an explicit route, hold **Shift** while invoking that same action: **Shift+C** by default. The animation panel also has a **Chain route…** button. If the rebound Chain chord already includes Shift, it retains quick-chain behavior; use that button to edit the route. The editor numbers the sprockets in the viewport and lists those same numbers. Use **Up/Down** to define the cyclic visit order and **Outer/Inner** to choose each wrap. The last entry connects back to the first. **Reverse order** reverses traversal while retaining each sprocket's wrap choice and physical route. Starting suggestions are deterministic; the original selection order is never the route contract.

An outer wrap encloses its sprocket on the main loop; an inner wrap bends the chain the other way around an idler. Inner wraps reverse the sprocket's world rotation relative to outer wraps. This does not mean that two sprockets may use a crossed two-wheel belt: a planar chain must form one simple closed contour. Some orders and wrap combinations are physically impossible. Their preview is hidden, the reason is displayed, and **Apply route** stays disabled. Move sprockets first when the chosen route has no clearance.

The cyan preview and numbered markers are private. They do not transmit motion or enter saves, copies, collaboration presence or undo history. **Apply route** creates one undoable edit, retaining an existing chain's identity. **Cancel**, **Escape**, focus loss, loading or a shared revision discard the preview. The editor captures scene editing while camera navigation remains available. **Remove chain** removes the existing connection as one undoable edit.

## Geometry and motion

`ChainRouteGeometry` constructs signed common tangents between circles. Inner and outer choices determine tangent branches and arc curvature together, rather than choosing each segment independently. The winding follows the ordered planar polygon, so reversing the order or flipping a sprocket face cannot introduce long unintended wraps. Validation rejects duplicate/missing members, incompatible pitches, skew/offset planes beyond the existing alignment tolerances, nonuniform/nonpositive scales, overlapping sprockets, degenerate wraps, blocked runs, crossing runs, insufficient separated-run clearance, excessive contour size and incorrect total winding.

Rendering uses measured tooth-tip radii plus ribbon half-width and maximum arc-chord sagitta. Straight runs are subdivided at wrap resolution to keep Unity's ribbon from folding at arc joins. Mechanical transmission continues using tooth counts and chain pitch, independently of those visual radii. The same contour supplies wrap signs to the simulation graph and texture travel. Baseline evaluation remains reversible and animation previews keep the normal save/commit contract.

A missing, deleted or temporarily incompatible endpoint hides the contour and disables transmission. Restoring the endpoint/valid pose restores the existing logical chain. Incomplete or invalid local contours are omitted from ordinary scene snapshots. Complete endpoint copies retain cyclic order and wrap choices while receiving fresh endpoint and chain identities. This includes offline Alt/axis copies and frozen P/clipboard/build imports; canceling temporary copies removes their chains. Undoing endpoint duplication/deletion hides incident chains until redo/restoration.

## Persistence and collaboration

`ChainData` retains `members` and adds optional binary fields `id`, `routeVersion` and `wraps`:

- **Version 0** (missing/default): `members` is the legacy unordered endpoint set; `wraps` is absent or empty. Its outer hull is computed deterministically. Existing binary and JSON builds need no migration.
- **Version 1**: `members` is a cyclic route, and `wraps` has exactly one integer per member: **0 outer**, **1 inner**. No duplicate members, unknown versions, omitted entries or other wrap values are accepted.

Saving an existing legacy chain does not silently change its routing mode. Editing and applying it writes version 1. Build dirty comparison includes route adjacency and per-member wraps, with cyclic rotations/reversal treated as equivalent. New saves retain chain identity; copies remap endpoint IDs and allocate a fresh chain ID. Unknown or malformed explicit route data is rejected before transfer/materialization, and file loading preflights explicit geometry before replacing the current build. Legacy malformed optional records keep the previous skip behavior.

Collaboration protocol **0.7.0-alpha** carries the same route metadata in `ChainRecord`. Endpoint sets still identify duplicate connections. Explicit routes are canonicalized only by cyclic rotation/reversal with wraps attached to their members; they are never sorted as an unordered set. Hashes and personal history include route data; legacy route hashes remain byte-compatible for durable recovery. Old 0.3–0.6 rooms can be recovered, but helpers and participating clients must be rebuilt together.

Apply/remove uses `SetChains`, retaining the existing chain ID, entity versions, tombstones, endpoint leases and expected versions. Copies, accepted saves/exports, deletion and undo/redo retain the route. Remote clients materialize from accepted order/wrap metadata deterministically. The authority validates structure and existence; Unity clients validate physical geometry. Structurally valid accepted entities remain logical entities when a later endpoint transform temporarily invalidates their contour, including across remote rematerialization. Such a contour stays hidden and cannot transmit motion.

## Winch and pulley ropes

Select one Winch Drum and optionally preselect VEX Pulleys. Open **Rope route…** in the Simulation panel, or press **Shift+C** with the drum selected and no sprockets selected. The editor numbers the drum, each pulley, and the end attachment in the viewport.

The selected drum gets a starting attachment automatically. Use **Set drum point…** and click the groove to change its angle. Use **Pick end point**, then click a surface or mounting hole on a separate part. Hole picks use the bore center. The end should lie in the groove plane. Use **Add pulley**, **Up/Down**, and **Outer/Inner** to set the guide order and wrap side, then check the cyan preview. **Reverse pulleys** reverses just the guides and retains the two attachments.

If a selected pulley or end attachment is out of plane, the editor offers **Move into plane** or **Keep current pose**. The drum stays fixed. A loose pulley rotates to the closest parallel axis and moves its groove into the plane. An unmounted end part translates with the picked point. A mounted pulley slides along a compatible axle while it can stay seated. An incompatible axle, fixed mounting, or another rope may require manual repositioning. A confirmed alignment is its own undoable pose edit, and **Apply route** saves the rope separately. **Review alignment…** brings back a dismissed suggestion.

Orange reticles show body overlaps involving route parts, including existing overlaps and new ones at the proposed alignment. The matching route rows are tinted orange. These warnings allow alignment and Apply. The rope path still needs valid wraps, tangents, and enough length.

The available length starts at 48 inches and accepts a positive decimal in inches. Routed length sums the straight tangent runs and circular wraps of the 1/8-inch rope centerline. The editor shows how many inches remain, or how far the path exceeds the budget. Apply is available when the path is clear and within budget. A saved build has one rope per drum. Select the drum to reopen its route, edit it, or remove it. Each Apply or Remove is one undo step.

Build files and complete copies retain both part-local attachment points, pulley order, wraps, and the available length. Copies receive fresh endpoint and route identities. A missing or misaligned part hides the rope and restoration returns its path. Builds preserve complete route metadata if the parts later move out of alignment. Shared Apply and Remove are versioned room edits with leases on both attachments and all pulleys. Complete copies, deletion of an incident endpoint, undo/redo, and accepted saves and room recovery preserve the corresponding topology.

### Tool 5 winch preview

Mount a drum on the driving shaft and route it over one fixed redirect pulley to the load. Tool 5 uses the same plane tolerance as the rope editor, so the groove and attachment may be up to 0.035 inches from the drum plane. The projected final straight span defines the load axis, shown on the animation panel. Select the drive shaft and open Tool 5. Play winds in the rope. Scrub the timeline in either direction to move the load and rotate the pulley. If a driven rope cannot move, the panel shows the cause and leaves the assembly at rest. Take-up stops before the load reaches the groove. Payout is limited by the partial wrap and the complete turns the available length can supply.

A ratchet on the drum shaft and a nearby pawl mounted on a separate stationary shaft enable the **Pawl engaged** control. Each preview starts engaged when that hardware is present. Engagement allows take-up and blocks payout from the preview's starting pose. Toggle the pawl to preview payout. **Set Pose** saves the evaluated part poses as one undo step. Cancel restores the starting poses. The pawl control and all scrubbing and playback stay private in a shared room. Confirmed poses use the normal shared simulation transaction. The drum uses a constant effective radius. It shows a complete wrap while a full turn remains on the drum, then shows the final partial wrap down to the attachment.

## Validation

See [VALIDATION.md](VALIDATION.md) for Unity commands. `ChainContourValidation.Validate` checks numerical contours, full ribbon coverage from both sides, inner curvature (including adjacent inner sprockets), finite/sample-count bounds, reversed order, flipped faces, oblique planes, mechanical signs, texture travel, binary/JSON compatibility (including binary fields omitted by an old writer), canonical remote materialization and malformed geometry/metadata. `ChainContourValidation.Render` adds front/back inner-idler images to the existing unequal-size probes.

`ChainRoutingValidation.Smoke` exercises the actual Shift+C/controller and UI Apply path, preview/save isolation, reversal, cancellation, route creation/edit undo/redo and stable identity, direct/P/clipboard copies, endpoint deletion/restoration and binary/JSON scene loads. `-chainRoutingRenderProbe` captures the editor. Existing mechanism, simulation, transfer and collaboration smoke suites cover shared paths. The collaboration lab checks canonical routes, malformed route rejection, durable history and both network transports.
