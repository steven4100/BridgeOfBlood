# Bridge of Blood -- Codebase Map

Short reference for where systems live and how data flows. Update when adding major systems.

---

## Script layout

| Folder / area | Purpose |
|---------------|--------|
| `Assets/Scripts/` | All C# (no sub-namespace by folder; some use `BridgeOfBlood.Data.Spells` etc.) |
| `Assets/Scripts/Services/` | Session services registered on `ServiceLocator` (e.g. `IMapService`, `ISpellModificationService`) |
| `Assets/Scripts/Spells/` | Spell authoring, cast flow, attack entities, modifications. `LoopedSpellCasterManager` (scene behaviour) manages per-slot `SpellCastController` prefabs. A committed aim is submitted to `ISpellCastRequestService` (`CombatSimulationController`), which buffers it until the next tick. |
| `Assets/Scripts/Input/` | Pointer focus and click routing: `InputManager`, `InputActionMap`, `InputContext`, `InputReciever`. `LoopedSpellCasterManager` owns the round's `InputManager`. The on-deck `SpellCastController` submits a `SpellCastRequest` to the domain inbox. |
| `Assets/Scripts/Systems/` | Combat pipeline: collision, hit resolve, chain, damage, pierce, expiration, damage numbers, telemetry aggregation |
| `Assets/Scripts/Enemies/` | Enemy manager, movement, culling, spawner, grid, render; `EnemyRigidBodyTestBed` (Verlet rigid body test harness), `EnemyKnockbackTestBed` (click-to-knock-back harness for the game-loop presenter). Game-loop bodies live in `Scripts/Presentation/EnemyRigidBodyPresenter` |
| `Assets/Scripts/Data/` | Shared enums, runtime/authoring structs (Enemies, Idols, Shared, Shop) |
| `Assets/Scripts/Presentation/` | Combat presentation: `CombatPresentationDriver` (materials/atlas on the component), damage numbers, VFX, spell renderers (`SpellRenderer` / `SpellRenderManager`), attack-entity views (`AttackEntityRenderer` / `AttackEntityRenderManager`) |
| `Assets/Scripts/Player/` | Player, PlayerRenderer |
| `Assets/Scripts/Editor/` | Unity editors/drawers (e.g. AttackEntityData, `ScriptableObjectImplementsDrawer`, Probability Editor) |
| `Assets/Shaders/` | DamageNumberUnlit, EnemyIndirectUnlit |
| `Assets/Rendering/` | Sprite rendering system (atlas-based GPU instanced) |
| `Assets/Rendering/Authoring/` | `SpriteEntityVisual` ScriptableObject (designer-facing, references Sprite); `StrokeShape` (authored stroke figure) |
| `Assets/Rendering/Runtime/` | `SpriteFrame`, `SpriteRenderDatabase`, `EntityVisual`, `SpriteInstanceData` (no Sprite dependency); `Stroke`, `QuadraticBezier`, `EnemyVisuals`; `StrokeConnection`, `StrokeStyle`, `StrokeShapeInstance` |
| `Assets/Rendering/Rendering/` | `SpriteInstancedRenderer`, `SpriteInstanceBuilder` (GPU instanced draw via RenderMeshIndirect); `EnemyScreenSpaceRenderer`, `BuildEnemyVisualsJob`, `StrokeRenderer`, `StrokeBuffer`; `StrokeShapeRenderer`, `BuildStrokeShapeJob`; `StrokeTestBed` (one stroke between two Transforms for shader iteration, scene `Assets/Scenes/StrokeTest.unity`, draws in edit mode); `EnemyRigidBodyDebugRenderer` (particles and constraints) |
| `Assets/Rendering/Editor/` | `SpriteAtlasBuilder` (menu: Tools > BridgeOfBlood > Rebuild Sprite Rendering Data); `StrokeShapeEditorWindow` (menu: Window > Bridge of Blood > Stroke Shape Editor) |
| `Assets/Rendering/Shaders/` | `InstancedSprite.shader` (URP unlit, atlas UV remap), `Stroke.shader` (camera-facing quadratic ribbons), `EnemyScreenSpace.shader` (enemy head and eye quads), `RigidBodyDebugUnlit.shader` (instanced debug spheres and boxes) |
| `Assets/Rendering/Data/` | Baked `SpriteEntityVisual` assets (e.g. FireballVisual, NeedleVisual) |

---

## Sprite rendering (atlas-based)

Three-layer system: Authoring > Editor Bake > Runtime.

- **Authoring**: `SpriteEntityVisual` (ScriptableObject) holds a `Sprite` reference and `scale`. Only layer that touches `UnityEngine.Sprite`. Assigned to `EnemyAuthoringData.visual` and `AttackEntityData.visual`.
- **Bake**: `SpriteAtlasBuilder` (editor menu) finds all `SpriteEntityVisual` assets, packs sprites into a texture atlas via `Texture2D.PackTextures`, computes UV frames, writes `SpriteRenderDatabase` asset, and stamps `bakedFrameIndex` back onto each visual.
- **Runtime**: `Enemy` and `AttackEntity` structs carry `EntityVisual` (frameIndex + scale), populated from authoring data at spawn. `SpriteInstanceBuilder.Build(enemies, attacks)` builds a combined `SpriteInstanceData[]` by looking up `SpriteRenderDatabase.frames[frameIndex]`, then `SpriteInstancedRenderer.Render` issues a single `Graphics.RenderMeshIndirect` draw call. Shader `InstancedSprite.shader` remaps quad UVs via `lerp(uvRect.xy, uvRect.zw, meshUV)`.
- **Debug**: `AttackEntityDebugRenderer` (under Presentation) still renders hitbox shapes (circles/rects) on top of sprite visuals. Rects are drawn rotated by `AttackEntity.direction`; sprite instances stay axis-aligned.

Visual data flow: `SpriteEntityVisual.bakedFrameIndex` > `EnemyAuthoringData.CreateRuntimeEnemy` / `AttackEntityModificationApplicator.BuildRolledEntity` > `EntityVisual` on entity struct > `SpriteInstanceBuilder` > `SpriteInstancedRenderer`.

**Bootstrap**: Materials and `SpriteRenderDatabase` serialize on scene/prefab `CombatPresentationDriver` (not `GameConfig`). The driver owns `CombatPresentationLayer` and draws on `SimulationCompleteEvent`; simulation never constructs or calls presentation. After `ServiceLocator` registration, bootstrap raises `ServicesRegisteredEvent` (always via `ServicesRegisteredEvent.Raise()`, never `Bus.Raise(new ...)`); presentation, brush, shop, and inventory UI bind services in response to that event. The event is **sticky**: it records its last raise in `ServicesRegisteredEvent.LastRaised`, and subscribers use `ServicesRegisteredEvent.SubscribeAndCatchUp(handler)` / `Unsubscribe(handler)` so objects spawned or enabled after bootstrap still bind immediately.

---

## Enemy screen-space rendering (scaffold)

Independent of the sprite atlas path.

- **Game loop**: `EnemyRigidBodyPresenter` (`Scripts/Presentation/`) gives combat enemies bodies. On `ServicesRegisteredEvent` it resolves `IEnemyQuery` (`Scripts/Services/`, implemented by `EnemyManager`, registered by game, lab, and `MapModScene`) and `IMapService`; the simulation never references it. All work runs in `SimulationCompleteEvent` once the playfield transform is published. The presenter takes `IEnemyQuery.Buffers` once per event and indexes `Ids` and `Motion` directly.
  - Body `i` is enemy slot `i` for the whole round, because slots are not recycled until `EnemyManager.Clear`. The body list resets when `IEnemyQuery.ResetCount` changes or `EnemyBuffers.SlotCount` shrinks, then appends one body per new slot. Each new body is an upright pose at `LocalToWorld` × the slot's playfield position, with the playfield's rotation and no scale, so preset lengths, stroke radii, and gravity stay in world units. The torso stands straight. Arms, elbows, and knees vary within `EnemyOriginalPoseConfig.limbHeightVariance` and `limbAngleVariance`, seeded by the slot index, and the hip limit clamps the leg lean so the pose starts inside the joint limits. Map-object slots (`EnemyId.IsMapObject`) get an empty body: the solver, debug draw, and stroke draw (an invisible head row and two invisible strokes) all skip it.
  - Live slots write only the hip's XZ to the enemy (position and previous). Limbs stay put so the solver pulls them into place. `KnockbackEvent`s kick the hip upward (`previousPosition.y -= strength * upSpeedPerStrength * dt`); gravity owns Y. The hip keeps inverse mass 1. Dead slots clear `active` and tracking, so they are neither solved nor drawn until the round resets.
  - The solver steps only when `simulationAdvanced`, with the event's `deltaTime`. The presenter passes hip XZ lock targets so each integrate / constraint / friction pass keeps the hip on the enemy while limbs settle. The floor is the world Y of the playfield's bottom edge (`LocalToWorld` × `(0, -height/2, 0)`). The presenter draws through the `EnemyRigidBodyDebugRenderer` and `EnemyScreenSpaceRenderer` references behind `drawDebug` / `drawStrokes`.

`EnemyRigidBodyTestBed` (`Scripts/Enemies/`) is the test harness: on enable it spawns `enemyCount` upright bodies from the shared preset at random points over a floor rectangle centered on its Transform (random hip height, full random yaw, pitch and roll within `maxTiltDegrees`, deterministic from `seed`). Limb variation uses the same preset fields, with a seed drawn from that stream. Every frame it steps them with the Verlet solver (no hip XZ lock) and passes them to `EnemyRigidBodyDebugRenderer` and `EnemyScreenSpaceRenderer` (both required references, each gated by its own `drawDebug` / `drawStrokes` toggle). Bodies live in world space after spawn; R or the context menu respawns them.

`EnemyKnockbackTestBed` (`Scripts/Enemies/`, scene `Assets/Scenes/EnemyKnockbackTest.unity`) tests knockback animation through the game-loop path. It owns only an `EnemyManager` and `EnemyMovementSystemLinear`, and registers `IMapService` / `IEnemyQuery`. It fills a circle with enemies (sunflower spread, move speed × `moveSpeedMultiplier`, 0 by default). Each frame it raises `SimulationCompleteEvent` with that frame's `knockbackEvents`, so `EnemyRigidBodyPresenter` animates them as in a round. A left click adds `KnockbackSystem`'s radial impulse (`strength` along the click-to-enemy direction) to every enemy whose hurtbox overlaps `hitRadius`, writes it into `EnemyMotion.knockbackVelocity`, and appends a matching `KnockbackEvent` (no attack entity or damage, because `KnockbackSystem` skips 0-damage events). An IMGUI panel exposes strength, radius, time scale, and Reset (also R).

- **Debug draw**: `EnemyRigidBodyDebugRenderer` (`Rendering/Rendering/`) is humanoid-agnostic. `BuildRigidBodyDebugInstancesJob` (Burst `IJob`) appends one matrix per particle (built-in sphere scaled to `particleRadius`) and one per distance constraint (built-in cube stretched along the segment, `constraintWidth` thick). Fixed-length constraints (bones) and range constraints (joint limits) go to separate lists, each with its own color and toggle. Each category is one `Graphics.RenderMeshInstanced` call with its own `MaterialPropertyBlock` color, using `RigidBodyDebug.mat` (`RigidBodyDebugUnlit.shader`, URP unlit instanced, fixed-direction shade). A new constraint type should add its own category (list, mesh, color, toggle) rather than a new renderer.

- **Rigid body**: `EnemyRigidBodyBuffers` (`Data/Enemies/EnemyPose.cs`) stores all bodies' particles in parallel SoA `NativeList`s (`positions`, `previousPositions`, `inverseMasses`, body-major at `body * HumanoidTopology.ParticleCount + particle`) plus a per-body `active` byte flag. Inactive bodies (map objects and dead slots) stay in slot order and are skipped by the solver and renderers. Particle indices are `HumanoidTopology` (14 particles: hip, shoulders, head, elbows, hands, knees, feet, left/right hip joints). `DistanceConstraint`s are built once per preset via `EnemyRigidBodyFactory.CreateConstraints` into a shared `NativeArray<DistanceConstraint>` (26 entries) owned by each simulator (`EnemyRigidBodyPresenter`, `EnemyRigidBodyTestBed`) rather than duplicated per body. A `DistanceConstraint` keeps its particles between `minLength` and `maxLength`.
  - 20 bones have equal bounds. The torso is a braced triangle (hip to each shoulder, plus shoulder to shoulder); the head is tied to both shoulders. The pelvis is the hip plus left/right hip joints `pelvisWidth` apart, each tied to the hip and both shoulders so it cannot hinge. Arms hang from the shoulders and each leg from its own hip joint. A bone between the knees holds `kneeDistance`. The center `Hip` is the stroke anchor; in the game-loop presenter it is unlocked so gravity owns Y while XZ tracks the enemy.
  - 6 joint limits are range constraints across the elbows (shoulder to hand), knees (hip joint to foot), and hips (shoulder to knee, which caps how far the thigh swings from the torso). The minimum comes from `EnemyJointLimitConfig` (`minElbowAngle`, `minKneeAngle`, `minHipAngle`, the inner angle at the joint) via the law of cosines; the maximum is the straight limb. They limit how far a joint folds, not which way: the flat torso gives no front/back reference. `EnemyRigidBodyFactory.WriteUprightPose` writes the bind pose directly into `EnemyRigidBodyBuffers` from `EnemySkeletonConfig` / `EnemyOriginalPoseConfig` / `EnemyJointLimitConfig` (all on `EnemyVisualPreset`). `limbHeightVariance` and `limbAngleVariance` spread the limbs around that upright hang.
- **Solver**: `EnemyVerletSolver.SolveEnemies(buffers, constraints, dt, gravity, floorY, iterations, damping, friction)` runs `SolveEnemyRigidBodiesJob` (Burst `IJobParallelFor`, one body per index, reading/writing the parallel arrays in place). Per active body: damped Verlet integration with gravity (`dt` clamped to `MaxDeltaTime`), then `iterations` passes of distance constraints (inverse-mass weighted, correcting only toward the nearest bound when outside [min, max]) followed by the floor plane, then floor friction once. A particle below `floorY` is pushed up and loses its vertical velocity. `friction` is the fraction of its horizontal velocity removed that step (0 slides, 1 sticks); it runs after the iterations so it does not compound with the iteration count. An overload accepts optional hip XZ lock arrays; when set, each locked hip's X and Z (position and previous) are rewritten to the target after integrate, after each constraint/floor pass, and after friction. `EnemyRigidBodyPresenter` uses the lock; `EnemyRigidBodyTestBed` does not. Both expose `damping` and `friction`. Particles with zero inverse mass are pinned.

- **Preset**: `EnemyVisualPreset` (`Data/Enemies/EnemyVisualPreset.cs`, menu BridgeOfBlood/Enemies/Enemy Visual Preset) holds a uniform `scale` plus the existing structs: `EnemySkeletonConfig`, `EnemyOriginalPoseConfig`, `EnemyVisualConfig`, `EnemyStrokeConfig` (control-point offset and the two stroke radii), `EnemyColorConfig`, and `EnemyDebugSkeletonVisualationConfig`. `EnemyVisualConfig.innerHeadRadius` is the inner circle as a fraction of the head. `EnemyVisualConfig.headBobAmplitude` / `headBobFrequency` drive a presentation-only head bob along torso up. `EnemyVisualConfig.innerHeadLookMaxOffset` / `innerHeadLookMinDistance` drive the inner-circle look-at toward the mouse. `EnemyRigidBodyTestBed` and `EnemyScreenSpaceRenderer` both reference one asset, so a preset drives the spawned skeleton and the strokes together. Consumers read `ScaledSkeleton` / `ScaledOriginalPose` / `ScaledVisual` / `ScaledStroke`, which multiply every world-unit length by `scale` (angles, colors, frequencies unchanged). Constraints are rebuilt on respawn (test bed) and on round reset (presenter), so a new `scale` reaches the skeleton then; heads and strokes update immediately. `DefaultEnemyVisualPreset.asset` is the starting preset.
- **Visuals**: `EnemyVisuals` (head position + radius, plane anchor = hip, inner head position + radius) in `Rendering/Runtime/EnemyVisuals.cs`. Strokes are a separate `Stroke` row (`Rendering/Runtime/Stroke.cs`): one `QuadraticBezier` (hand → derived control → foot) plus the same hip plane anchor. Both layouts are explicit, one 16-byte row per point, matching the HLSL `float4` structs. `innerHeadRadius` 0 hides the eye. `Stroke.visible` / `EnemyVisuals.visible` 0 collapses that quad.
- **Conversion**: `AimEnemyInnerHeadsJob` writes a world-space offset per body toward a mouse look target, clamped by `innerHeadLookMaxOffset` and zeroed when closer than `innerHeadLookMinDistance` or when `showInnerHead` is 0. `BuildEnemyVisualsJob` (Burst `IJobParallelFor`, `Rendering/Rendering/EnemyVisualsBuilder.cs`) writes one world-space visual per body and two strokes (left, then right) at `i * StrokesPerBody`. Row `i` is body `i`. The drawn head is offset along torso up by `headBobAmplitude * sin((time * headBobFrequency + phase) * 2π)`, with phase from the body index so a crowd does not lockstep; the Verlet head particle is unchanged. The inner head is `head + offset` with radius `headRadius * innerHeadRadius` when `showInnerHead` is set, else 0.
- **Draw**: `EnemyScreenSpaceRenderer.Draw(positions, active, showInnerHead, depthOffset)` resolves the mouse through `IMapService.TryScreenPositionToMapPosition(CENTER_LEFT)` and `LocalToWorld`, runs aim → build, and writes a double-buffered `GraphicsBuffer` of heads plus a `StrokeBuffer` (the shared two-buffer stroke swap). It hands that buffer to `StrokeRenderer.Draw` with a `StrokeStyle`, then issues `Graphics.RenderPrimitives` for the heads (6 vertices per enemy, instance count = enemy count). Both draws pass `StrokeRenderer.AlwaysVisible` as `RenderParams.worldBounds`, because `RenderPrimitives` frustum-culls and these quads are always on screen. `StrokeRenderer` is the shared ribbon drawer: any system can fill a `Stroke` buffer and pass it to `Draw`. There are no per-instance matrices or instancing batch limits. Both draws are in the Transparent queue. The head plane sits 0.001 world units closer than the strokes, so the head stays in front of the limbs whichever draw the camera sorts first. ZTest on / ZWrite on. Every camera projects the same world data itself, so the Scene view matches the Game view.
- **Shaders**: `Rendering/Shaders/Stroke.shader` (`BridgeOfBlood/Stroke`) reads `_Strokes[SV_InstanceID]`, builds a camera-facing plane at the stroke's anchor depth plus `_StrokeDepthOffset` (clamped past the near clip), and emits the `SV_VertexID` corner of the padded rect around that one curve. Orthographic keeps view XY; perspective slides each point along its view ray to the plane, so the stroke covers the same pixels as its 3D joints. The fragment's coverage is an `fwidth` antialiased distance: the nearest of 8 chords along the quadratic, with radius blending from `controlPointRadius` at the control point to `endRadius` at the farther endpoint (`_StrokeRadii`). The same chord walk gives an along-stroke coordinate (arc length, 0 at `p0` to 1 at `p2`), a signed side, and the chord tangent. Each stroke stretches a window (`_NormalSection`) of the shared `_StrokeNormalMap` along its length, placed by a hash of its row (`SV_InstanceID`), so a limb keeps its patch while it moves. The normal is shaded half-lambert against `_StrokeLightDir` (view space) relative to the flat result: turning away from the light darkens `_StrokeColor`, turning toward it adds `_HighlightColor`, so black strokes still catch light and a flat normal leaves the color unchanged (`_NormalStrength` blends). Procedural 1D Perlin noise (3 octaves, no texture) runs along world arc length (`_NoiseFrequency`), seeded per stroke row and per side, and scales the radius by up to ±`_EdgeNoiseStrength` for a brush edge; `StrokeRenderer` widens the quad padding by that fraction. A tip mask covers `_TipMaskLength` of the stroke at each end (fraction of total length, smoothstep falloff toward the middle); inside it, 2D gradient noise over (arc length, signed side), stretched along the stroke and scaled by `_TipPerforationScale`, shrinks the radius by up to `_TipPerforationStrength` (above 1 the tip splits into holes and streaks), for a dry-brush end. Perforation only eats inward, so padding is unchanged. The normal map and tunables live on `Stroke.mat`. `Rendering/Shaders/EnemyScreenSpace.shader` does the same projection for the head circle and the inner circle only, and composites the eye over the head. `EnemyColorConfig` on the preset sets limb, head, and inner-head color. `EnemyStrokeConfig.controlPointOffset` moves both control points off the shoulder–hip midpoint in each body's own frame: +Y from the hip to the shoulder midpoint, +X along the shoulder line, mirrored per side so +X is outward. The frame follows the simulated body as it tips over. The stroke quad is padded by the larger radius (times `1 + _EdgeNoiseStrength`) plus `edgeMargin`; the head quad is padded by `edgeMargin` past both circles.

---

## Stroke shapes (authored)

Static figures drawn with the same ribbons as enemy limbs. They are visuals only and are never simulated.

- **Asset**: `StrokeShape` (`Rendering/Authoring/`, menu BridgeOfBlood/Rendering/Stroke Shape) holds object-space `points` and `connections`. Each `StrokeConnection` is three point indices: start, control, end. A control point is an ordinary point. The asset also holds a `StrokeStyle` (control-point radius, end radius, edge margin, color; one per shape) and an object-space `planeAnchor` whose view depth places the flattening plane. `OnValidate` asserts that connection indices are in range.
- **Runtime**: `StrokeShapeRenderer` (`[ExecuteAlways]`, `Rendering/Rendering/`) needs a `shape` and a `StrokeRenderer` reference. On enable, or on `SetShape`, it copies the asset into its own `StrokeShapeInstance` (`NativeArray`s, nothing writes back). Each draw runs `BuildStrokeShapeJob` into a `StrokeBuffer` (Burst, one row per connection, points moved by the Transform's `localToWorld`) and calls `StrokeRenderer.Draw`, one draw call per shape. Play mode draws in `LateUpdate`. Edit mode draws in `RenderPipelineManager.beginContextRendering`, so the Scene view shows the shape without a player loop update. `StrokeRenderer` is also `[ExecuteAlways]` so its property block exists in edit mode.
- **Editor**: `StrokeShapeEditorWindow` edits an in-memory working copy (`HideFlags.DontSave`).
  - Rendering: the shape renders only in the window's bottom preview panes, never in the scene. A hidden (`HideAndDontSave`) host object carries the `StrokeRenderer` (with `Stroke.mat`) those panes draw through. Scene view handles edit the points at the world origin.
  - Session: New, Load Target (clones an asset), Save (`EditorUtility.CopySerialized` into the target), Save As (`AssetDatabase.CreateAsset`).
  - Selecting points: in the Scene view, click a point to select it, or Shift+click to add it to the selection. Control points are drawn smaller and in cyan.
  - Editing points: a position handle moves the whole selection, with optional snapping. Ctrl/Cmd+click adds a point on the camera-facing plane through the last selected point.
  - Hotkeys: C connects the selection (two points adds a midpoint control point; three points are start, control, end in selection order). M mirrors across X, sharing points at X = 0. The Delete command removes points and the connections that use them. Esc clears the selection.
  - Overlays and panel: dotted hull lines show each connection's control polygon. The panel has style, plane anchor, a point list, and a connection list (reverse and delete).
  - Bottom previews: `StrokeShapePreviewPanel` holds two `PreviewRenderUtility` panes sharing one orbit camera (drag empty space to orbit, scroll to zoom, Frame, Orthographic). A splitter bar above the panes drags to resize them; the editing panels keep at least 160 points. Clicking within 8 points of a point in either pane selects it (Shift toggles). Dragging a selected point moves the whole selection in the camera plane, snapped when snapping is on, as one undo step. The panel reports picks and drags through callbacks; the window owns selection and edits. The left pane draws the grid, axes, points, sampled curves, hulls, and plane anchor with GL lines and quads. The right pane uploads the shape's `Stroke` rows and calls `StrokeRenderer.Draw` with that preview camera and layer 31, so it shows the actual flattened 2D output for that view. `StrokeRenderer.Draw` takes an optional camera and layer for this.
  - While the window is open, the default Transform tool is hidden and empty-space clicks clear the point selection instead of selecting scene objects. All edits go through Undo.

---

## Spell cast flow

1. **Entry**: `GameManager` / lab bootstrap (`LabbingScene`) create `CombatSimulationController` and register session services (`IMapService`, inventory/shop/wallet, `CombatSimulationController`, `ISpellModificationService`, `ISpellCastRequestService`) on `ServiceLocator`, then raise `ServicesRegisteredEvent`. `CombatSimulationController` implements `ISpellCastRequestService`. `LoopedSpellCasterManager` is a scene behaviour on the simulation rect: on `ServicesRegisteredEvent` it binds `ISpellInventoryService` and `CombatSimulationController.LoopedSpellCaster`, and instantiates one `SpellCastController` per loop slot from `SpellAuthoringData.castControllerPrefab` (local space is simulation space). A missing prefab throws when that slot is synced. Only the on-deck instance receives pointer input. That instance holds the aim state and draws the origin marker plus a direction arrow when `requiresDirection` is set. Spell previews stay on `SpellRenderManager` and still follow the cursor. The manager samples the pointer each frame. A committed aim submits one `SpellCastRequest` (requested, simulation-space origin, direction) to `ISpellCastRequestService`. The combat controller buffers those requests and applies one on each `Tick`, dropping it when `LoopedSpellCaster.LoopCount` has already reached `spellLoopsPerRound`. It does not reference the input manager. Casting proceeds via `LoopedSpellCaster.AttemptToCastNextSpell(...)` → `SpellCastResult` (didCast, spellId, invocationCount, loopCompleted, loopCount, isRecast). After timing, the caster evaluates prefix mana costs (`SpellModificationsApplicator.EvaluateLoopManaCosts`) against `GameConfig.totalMana`; if the next slot would exceed the budget, the loop completes and this attempt casts the first spell of the new loop (`loopCompleted = true`, `didCast = true` unless slot 0 is also over budget). `MulticastModificationData` resolves how many invocations that one paid slot produces. Extra invocations are queued automatically at the spell's authored `recastCooldown`, do not consume mana or loop slots, and each records a unique invocation. At most one invocation runs per frame, even when `recastCooldown` is 0. The next slot remains blocked until the queue is empty and the previous slot's resolved `castCompletionDuration` has elapsed after the final recast. The frame runner raises `SpellCastEvent` for the frame's invocation so presentation/audio see recasts. Telemetry treats the paid slot plus its recasts as one spell-cast window. The caster owns cast timing, mana gating, multicast queues, and on-deck flags; it carries no `ModificationSet` of its own.
2. **Mods injection**: each frame, after item evaluation, `SpellEmissionHandler.SetFrameModifications(mods)` injects the frame's `ModificationCatalog` (built fresh by `RoundController` / lab cast mods, treated as immutable for the rest of the frame). There is **no** `SpellAuthoringData.Modify` clone — mods are applied at spawn, not on the authoring asset. The same catalog is also published on `SimulationCompleteEvent.frameModifications` for spell preview renderers. UI (spell-tile hover) reads a resolved `ModificationSet` via `ISpellModificationService.GetSpellModCollectionForSpell` (`CombatSimulationController` implements it as `ResolveFor(spell.spellId)`), fills `SpellDescriptionUI`, then `HoverTooltip` reparents that element onto an overlay canvas and clamps it to the screen.
3. **Invoke**: `LoopedSpellCaster` owns multicast scheduling and calls `SpellEmissionHandler.Emit` once per due invocation at the paid press origin and forward. The emit reads `runtime.Definition` (`attackEntityEmitter` + `attackEntityData`). Recasts reuse that press origin and forward.
4. **Emit**: `SpellEmissionHandler.Emit` builds an `AttackEntityBuildContext` (authoring `AttackEntityData` + spell provenance + frame mods snapshot + `attributeMask`), resolves the projectile-count mod for emit count, and queues pending contexts; transform (position/velocity/direction) is filled at flush via `ctx.WithTransform`. Facing is the emit ray; a zero direction falls back to velocity, then +X. `AttackEntity.direction` is independent of velocity so a stationary pulse can still be oriented. Local +X of a rect hitbox lies along that vector. Emitter `emitDuration` staggers spawn times inside that one emit.
5. **Spawn**: `AttackEntityManager.Spawn(in AttackEntityBuildContext)` rolls stats + applies parameter mods via `AttackEntityModificationApplicator.BuildRolledEntity`, appends default policies, then each authoring `AttackEntityBehavior.ApplyTo(manager, index, mods, mask)` writes its contribution (chain/pierce/expiration/appliers/effect scalars) directly into the parallel lists by index. Attack entities do not own hit modifiers. Each spawn appends an `AttackEntitySpawnRecord` (`EntityId` + the `AttackEntityData` asset) for presentation. The asset is the type id; it is not copied onto the blittable `AttackEntity`.

**Key types**: `SpellAuthoringData`, `LoopedSpellCasterManager`, `ISpellCastRequestService`, `SpellCastController`, `ModificationCatalog`, `ModificationSet`, `ParameterModification`, `ParameterModificationMerger`, `SpellModificationsApplicator` (`ResolveEmitCount`, `ResolveMulticastCount`, `ResolveManaCost`), `MulticastModificationData`, `AttackEntityModificationApplicator`, `SpellEmissionHandler`, `AttackEntityBuildContext`, `FloatRange`/`AttackEntityBuildRngSeed` (`BridgeOfBlood.Data.Shared`), `AttackEntityManager`, `AttackEntity`, `AttackEntityBehavior`, `SpellCastResult`. There is **no** `AttackEntitySpawnPayload` — attack entities exist only as authoring data and as runtime `AttackEntity` + policy lists.

---

## Spell renderers

- **Authoring**: `SpellAuthoringData.rendererPrefab` (a `SpellRenderer`) — optional; spells with no world-space representation leave it empty.
- **Base**: `SpellRenderer` (abstract MonoBehaviour, `Presentation/`). `Bind(RuntimeSpell)` subscribes to cast/on-deck events; `Unbind()` detaches. Each frame, `SpellRenderManager` calls `SyncFrame(mods)` then `SyncOrigin(cursor)`. Subclasses implement `IsPreviewDirty()` / `OnPreviewRefresh()` to resolve only the preview fields they need from authoring (`attackEntityEmitter`, `attackEntityData`) + `ModificationSet`, rebuilding visuals when resolved values change.
- **Origin**: previews follow the live pointer. `SpellRenderManager` samples `IMapService.TryScreenPositionToMapPosition(CENTER_LEFT)` (the same conversion as cast clicks). The base class sets `localPosition` to that point plus the emitter's `RelativeToPlayerSpawnCriteria.offsetFromPlayer`; a missed ray leaves the last origin in place. Subclasses draw in local space around that. Instances are parented to the simulation zone rect, where local space is simulation space (same convention as `PlayerRenderer` / `AttackEntityDebugRenderer`).
- **Lifecycle**: `SpellRenderManager` (MonoBehaviour) binds `ISpellInventoryService` and `IMapService` on `ServicesRegisteredEvent` and reacts to `SpellsUpdated` — instantiates/destroys instances keyed by `spellId` and syncs sibling order to loop order. On `SimulationCompleteEvent`, pushes `frameModifications.ResolveFor(spellId)` and the sampled cursor into every bound renderer.
- **Shared math**: previews and spawns use the same helpers — `SpellModificationsApplicator.ResolveEmitCount` and `AttackEntityModificationApplicator.ResolveHitBox`.
- **Reference impls**:
  - `DebugSpellRenderer` — line mesh (emit rays + hitbox outline), tinted on deck / flash on cast.
  - `HoveringSphereSpellRenderer` — sphere at half resolved AoE radius, hovering on local Z (clearance above ground contact); on cast crashes to ground contact immediately, then rises back over `riseDuration`. Prefab: `Assets/Prefabs/SpellRenderers/HoveringSphereSpellRenderer.prefab`.

---

## Attack entity views

Per-type world views. The shared atlas draw still renders every attack sprite; a type with a view prefab draws that view in addition.

- **Authoring**: `AttackEntityData.rendererPrefab` (an `AttackEntityRenderer`) — optional; empty means no view. References: `DebugAttackEntityRenderer` on `FireballAttackEntity`; `EarthquakeAttackEntityRenderer` on `EarthquakeAttackEntity` (`Assets/Prefabs/AttackEntityRenderers/`).
- **Spawn log**: `AttackEntityManager.FrameSpawns`, exposed as `SimulationState.AttackEntitySpawns`. Each `AttackEntitySpawnRecord` is the entity id, the `AttackEntityData` asset, the spawn position, and the resolved AoE radius (sphere radius, or half the longer rect side, times hitbox scale). Cleared in `GameSimulation.ClearFrameCombatEvents` after `SimulationCompleteEvent`, and by `AttackEntityManager.Clear` on round reset. `CombatSimWaitRunner.Run` calls `ClearUnobservedFrameCombatEvents` so a fast-forward keeps the log until a frame is actually published. Removal clears the slot, so a one-frame pulse is already dead when the log is read; the snapshot is what its view draws from.
- **Manager**: `AttackEntityRenderManager` walks the log once, instantiates each type's prefab on first sight (parented to the simulation zone rect), calls `Adopt` for ids that pass `IAttackEntityQuery.IsEntityAlive`, and `PresentExpiredSpawn` for the rest. It then `Sync`s every live view. On `ServicesRegisteredEvent` it resolves `IAttackEntityQuery` from `ServiceLocator` (`AttackEntityManager` registered by game, lab, and `MapModScene`).
- **Earthquake**: `EarthquakeAttackEntityRenderer` draws one torus per shockwave. The ring's major radius grows from the impact point out to the snapshot AoE. The sim pulse dies the frame it spawns (`maxFrames` 1), so the ring is started from `PresentExpiredSpawn` and finishes on its own.
- **View**: `AttackEntityRenderer` keeps `EntityId`s aligned with a dense position list. `Sync` polls `IAttackEntityQuery.TryGetPosition`. New slots are one appended portion (`OnSlotsAdded(start, count)`). Dead handles are one descending index batch (`OnSlotsRemoved`) so the subclass swap-removes that portion in a single call. `IsEntityAlive` / `TryGetPosition` are O(1) generation checks, so a reused slot fails a stale handle.

---

## Combat pipeline (per frame)

Order of steps in `GameSimulation._steps` (after Move/BuildGrid/Cull/RemoveCulled):

1. **AttackTick** -- Move attack entities (`AttackEntityMovementSystem`), tick time (`AttackEntityTimeSystem`).
2. **Collision** -- `CollisionSystem`: overlap attack vs enemy circle > `CollisionEvent`s. Every enemy has an `EnemyHurtbox.radius` (authored on `EnemyAuthoringData`, or the placement radius for map objects). Slot identity lives on `EnemyId` (`IsAlive`, `IsMapObject`, `Generation`). Broadphase query radius adds the largest live hurtbox radius, computed by scanning live slots. Spheres overlap when distance &lt;= `sphereRadius * scale + radius`. Rects overlap when the closest point on the oriented rect (local +X = `AttackEntity.direction`) is within `radius`. The rect broad-phase radius stays the half-diagonal.
3. **Damage** (step name) -- `HitResolver.Resolve` (collisions > `HitEvent`s with attack base damage/crit/provenance, pierce/rehit filtering) > `ChainSystem.ResolveChains` (redirect projectiles, or exhaust chains if no target) > `HitModifierSystem.Apply` (each catalog `HitModifier` walks the hit list and edits bases in place) > `MapObjectRegistry.ProcessHits` (map-object behaviors read post-modifier hit damage and may start spell casts) > map-object `HitModifier`s (pass-through bonus matched against a set of attack ids) > `DamageSystem.ProcessHits` (weakness, crit roll, shock, health, emit `DamageEvent`/`EnemyKilledEvent`; map-object hits increment `enemiesHit` then skip health, damage events, kills, blood, knockback, and ailments) > `KnockbackSystem.Apply` (from damage events; radial from the attack center unless `KnockbackRuntime.useEntityDirection`, which pushes along `AttackEntity.direction`; mutates `EnemyMotion.knockbackVelocity` and emits `KnockbackEvent` with the applied strength) > `RecordRehitHits`. Then `MapObjectRegistry.Tick` advances map-object behaviors and flushes spell casts through `SpellEmissionHandler`. `DeadEnemyRemovalSystem` skips map objects.
4. **AttackExpire** -- `PierceSystem`, `ExpirationSystem`, `ChainSystem` each `CollectRemovals` into `_attackRemovalEvents`; `AttackEntityManager.ApplyRemovals`.

**Event types**: `HitEvent`, `DamageEvent` (enriched: per-type damage, spell provenance, kill/overkill), `KnockbackEvent` (enemy id + applied strength), `EnemyHitEvent`, `EnemyKilledEvent`, `AttackEntityRemovalEvent` (see `CombatEvents.cs`). Frame attack spawns are `AttackEntitySpawnRecord` on `SimulationState`, not a native removal-style list.

After the step loop, `CombatSimulationController` raises `SimulationCompleteEvent` on `SharedGameEventBus.Bus` before `GameSimulation.ClearFrameCombatEvents()`. The payload exposes `GameSimulation.SimulationState`, frame delta, simulation time, whether time advanced, the frame's `SpellCastResult`, `playerPosition`, and `knockbackEvents`. `TelemetryAggregator`, `CombatPresentationDriver` / `CombatPresentationLayer`, `AttackEntityRenderManager`, `GameAudioManager`, `EnemyPositionVfxController` subclasses, `EnemyRigidBodyPresenter`, and future completed-frame consumers subscribe instead of being called directly by the simulation runners.

---

## Combat telemetry

Hierarchical aggregation at five time scales: Frame > Spell Cast > Spell Loop > Round > Game.

- **Source**: Frame combat events (`DamageEvent`, `TickDamageEvent`, `StatusAilmentAppliedEvent`, `AttackEntityRemovalEvent`). Hits snapshot `enemyStatusAilments` at event time so intersection queries (e.g. crits on Frozen) are possible. Removals stay until `ClearFrameCombatEvents` (after `SimulationCompleteEvent`).
- **Queries**: `TelemetryStatArgs` define a query; `GetKey()` is its identity (no special keys per permutation). `TelemetryStatBase<float, TArgs>` evaluators live in `Assets/Telemetry/TelemetryStatBase.cs`.
- **Aggregator**: `TelemetryAggregator` subscribes to `SimulationCompleteEvent`, runs **subscribed** additive queries once per frame (plus per-spell when `FoldPerSpell`), and stores sparse `key → float` maps at each time scale. Spell-cast scope is one live window that opens on a paid slot press and keeps accumulating through that slot's multicast recasts (`isRecast` skips the reset). Always-on core args (hits, kills, damage-by-type, blood, ailments, duration, …) keep round flow and the debug viewer working. Extra keys come from equipped jokers/gems (`TelemetryStatValue`) rebuilt on `ItemsUpdated` / `SpellsUpdated`.
- **Derived**: DPS is not accumulated; it is `total_damage / duration` at read time.
- **Item values**: `TelemetryStatValue` serializes polymorphic `TelemetryStatArgs` and looks up `GetKey()` via `EffectContext.GetTelemetry`. For item eval, `MetricsScope.SpellCast` is remapped to the previous loop slot's per-spell totals in the Spell Loop store (forecast-safe; slot 1 reads 0). The viewer still shows the live current-cast aggregate.
- **Boundaries**: `SpellCastResult` drives loop reset. Round boundary via `EndRound()`.
- **Consumers**: Items and `RoundController` (round blood / kills) read sparse lookup. Snapshots carry window metadata (`FrameSnapshot`, …); values are keyed lookups. Telemetry Viewer dumps all subscribed keys.

**Key types**: `TelemetryStatArgs`, `TelemetryStatValue`, `TelemetryAggregator`, snapshot structs in `CombatTelemetry.cs`.

---

## Damage numbers

- **Source**: `DamageSystem.ProcessHits` fills `outDamageEvents` (`DamageEvent`: position, damageDealt, enemyIndex, isCrit, plus telemetry fields).
- **Spawn**: `CombatPresentationDriver` → `CombatPresentationLayer.HandleFrameComplete` on `SimulationCompleteEvent`, then `DamageNumberController.SpawnFromDamageEvents` > `DamageNumberManager.Spawn(position, damage, velocityX, isCrit)`. Scale from value and crit exclamation are applied in the manager.
- **Render**: Same frame-complete handler draws sprites, hitbox debug, and `DamageNumberRenderSystem.Render(numbers, rect, camera)` -- instance buffer with per-number scale and color (yellow for crit); shader `DamageNumberUnlit.shader` uses 11-cell atlas (digits + `!`).
- **Generic presentation hook**: `GameAudioManager`, `EnemyPositionVfxController` subclasses, and `CombatPresentationDriver` subscribe to `SimulationCompleteEvent` and read completed-frame buffers from the event's `SimulationState`; future presentation systems can use the same event without adding dependencies to `GameSimulation` or frame runners.

---

## Enemy-position VFX

- **Shared GPU bridge**: `EnemyPositionVfxController` owns a structured `GraphicsBuffer` of `Vector3` positions and uploads the active prefix to VFX Graph exposed properties `positions` and `count`.
- **Kill bursts**: `KillBurstVfxController` replaces the old blood-specific texture uploader. It converts frame `KillEvents` into buffer positions and calls `VisualEffect.Play()` for burst effects.
- **Hit bursts**: `HitBurstVfxController` reads frame `DamageEvents`, looks up each target's `maxHealth` (the slot stays readable after death until the round clears), and repeats that hit's position in proportion to `damageDealt / maxHealth`. BloodBurst's `particleId % count` then sprays more particles on bigger hits. `numParticles` is still a uniform multiplier on every slot.
- **Ailment tracking**: `IgnitedEnemyVfxController` scans live `EnemyBuffers` slots after each advanced simulation frame, filters `StatusAilmentFlag.Ignited`, and uploads all matching enemy positions for continuous VFX tracking.

---

## Modifications (spell stats)

- **Data model**: `ModificationCatalog` is frame-scoped and owns a global `ModificationSet` plus per-runtime-spell sets. `ModificationSet` indexes `IModificationData` lists by exact runtime type; consumers request their own channel via `Get<T>()`. Scalar channels such as `ChainModificationData`, `ProjectileModificationData`, and `DamageScalingModificationData` each **contain** a `ParameterModification`; they do not inherit from the numeric payload.
- **Parameter stacking**: `ParameterModification` wraps the three authoring values (`flatAdditive`, `percentIncreased`, `moreMultiplier`). `ParameterModificationMerger.Merge` filters typed channel entries by `SpellAttributeMask` and returns `ResolvedModifier` (`flat`, `percentIncreased`, `moreCombined`). It only aggregates; each consumer owns application, units, clamping, and integer conversion.
- **Effect → catalog**: `SpellModificationEffect` serializes an `IModificationData` channel. On `Apply`, the channel bakes its `IValue<float>` fields into constants and is added to the current spell's `ModificationSet`. `ModificationCatalog.FinalizeResolution` combines global + per-spell data after item evaluation.
- **Application (spawn-time)**: attack-entity behaviors pull only their channel types and write their own runtime columns. Damage behavior combines generic + per-type scaling; chain, pierce, crit, AoE, knockback, and duration apply their own formulas. Emission consumes projectiles; the caster consumes mana cost and cast speed. `AttackEntityModificationApplicator.BuildRolledEntity` still initializes common entity data without cloning authoring assets.
- **Application (hit-time)**: `HitModifier` is an `IEffect`. Item eval adds the same instance to the current spell's `ModificationSet.hitModifiers`. `HitModifierSystem` applies each catalog modifier once: global mods touch every hit, per-spell mods only hits whose `spellId` matches. `ConditionalHitModifier` bakes its predicate on `Apply`, then walks the hit list and writes matching bases through `AttackEntityModificationApplicator.Apply` (never written back to the stored entity). `DamageSystem` then commits the modified hit.
- **Hit-time exception**: `SpellModificationProperty` remains only as the hit-scratch dispatch key for `ConditionalHitModifier`; it is no longer the spawn/item catalog key.
- **Structural/test data**: damage conversions and extra-damage-as values are typed `IModificationData` wrappers. `SpellModificationsTestData` holds SerializeReference typed data plus its existing structural authoring lists and builds a `ModificationSet`.

### Item conditions and values (Effects/)

Items use `ICondition` / `IEffect` / `IValue<float>` (all in `BridgeOfBlood.Effects`). Composable building blocks:

- **Generic condition**: `ValueCondition` (`IValue<float>` lhs + `Comparison` + `IValue<float>` rhs). Replaces all domain-specific condition classes.
- **Combat telemetry values**: `TelemetryStatValue` (scope + polymorphic `TelemetryStatArgs` + coefficient). Reads sparse aggregator keys at frame/cast/loop/round/game scopes.
- **Spell invocation values**: `SpellInvocationValue` (property + coefficient) for scalar loop counters. `SpellSlotCountValue` (attributeFilter + coefficient) counts slots matching an attribute. `SpellCastCountByAttributeValue` (attributeFilter) counts casts of spells matching an attribute. `SlotAttributeCheckValue` (slot reference + attributeFilter) returns 1/0 for whether previous/current slot matches.
- **Spell invocation context**: `SpellInvocationContext` carries scalar counters plus `IReadOnlyList<RuntimeSpell> spells` (the full spell loop inventory). Populated each frame by `RoundController.EvaluateItems()` from `LoopedSpellCaster` state. Slot numbers are 1-based.
- **Shared**: `ConstantValue` (literal float), `ConditionalEffect` (AND conditions, then run effects), `ConditionEvaluator.Compare` for numeric comparisons. Composite nodes implement `GetDescription()` for player-facing sentences (`ConditionalEffect`: "If {conditions}, then {effects}").

**Key types**: `ValueCondition`, `SpellInvocationContext`, `SpellInvocationProperty`, `SpellInvocationResolver`, `SpellInvocationValue`, `SpellSlotCountValue`, `SpellCastCountByAttributeValue`, `SlotAttributeCheckValue`, `TelemetryStatValue` (see `Value.cs`, `Assets/Telemetry/TelemetryStatBase.cs`).

---

## Enemy spawning

- **Contract**: `IEnemySpawner.CollectSpawnRequests(time, playfield)` returns `EnemySpawnRequest` batches (`enemy` + playfield-local `positions`). `GameSimulation` only calls `EnemyManager.CreateEnemies` per request.
- **Runtime identity/storage**: `EnemyManager` stores enemies in stable SoA slots. Removing an enemy marks its slot dead and does not swap later rows. Dead slots are not reused until `Clear` at round reset, so a slot index names one enemy for the whole round and presentation can keep per-slot state by index (`IEnemyQuery`). The grid grows its per-slot arrays when `SlotCount` passes its capacity. Generations still guard every lookup; combat and ailment code carry `EntityId { Index, Generation }` and validate generation + alive state before direct slot lookup. `EnemyCount` is live count; `SpawnedThisRound` is cumulative creates since `Clear`; `EnemyBuffers.Length`/`SlotCount` includes tombstones. Slot metadata is `EnemyId` (`IsAlive`, `IsMapObject`, `Generation`). Each live enemy is a circle via `EnemyHurtbox.radius`, authored on `EnemyAuthoringData.collisionRadius`. `CreateMapObject` writes a map-object slot (placement radius, stationary, positive health) and does **not** increment `SpawnedThisRound`. Map objects skip movement, right-edge culling, death removal, health loss, and kill/blood telemetry. Their hits still spend pierce, chain, and rehit.
- **Ownership**: Each spawner implementation owns an `EnemySpawnTable` (serialized on the spawner). The active spawner lives on `RoundConfig.spawner` (`GameConfig.roundConfigs`), applied via `GameSimulation.ApplyRoundConfig` before each round reset.
- **EnemySpawner** (rate / left edge): per spawn event, table pick + `SpawnPattern` expansion + `positionScale` (private resolve on the spawner).
- **BrushStrokeEnemySpawner** (lab): brush circle fill is final placement; one table pick per drained batch; no `SpawnPattern` pass.
- **NoiseSheetEnemySpawner** (one-shot field): samples its layered noise grid and emits all matching positions on the first `CollectSpawnRequests` after `Reset`; subsequent collects return no requests. `GameSimulation.FlushSpawnerNow` drains this first batch immediately and rebuilds the grid for pre-simulation map mutations.
- **Round scaling**: `EnemyAuthoringData.WriteRuntimeColumnsAt` multiplies rolled move speed and health by the active round's `enemyMoveSpeedMultiplier` / `enemyHealthMultiplier`.
- **Pattern**: `SpawnPattern` (ScriptableObject): fill shape (circle/rectangle/triangle), spawn density (points per unit area), distribution (Random | Grid), optional omission zones. `SpawnShape` struct: type, center, size, rotation; helpers `GetArea()`, `Contains(point)`.
- **Editor**: `SpawnPatternEditor` (CustomEditor): edit shape/density/omissions, preview point count and points; Scene view draws fill and omission shapes plus preview points when asset is selected.

---

## Session state machine

High-level session flow is owned by `SessionFlowController`. `GameManager` ticks it each frame and copies `CurrentState` into `GameState`.

- **States**: `SessionState` is `Pregame`, `Round`, `Shop`, `MapMod`, `Lose`. The live machine registers `RoundController`, `ShopSessionPhase`, and `MapModSessionPhase`, and starts in shop. Pregame and lose phases exist but are not registered.
- **Context**: each phase defines a nested `Context`. `RoundController.Context` carries the runtime `GameConfig`. `MapModSessionPhase.Context` carries a positive placement count. Shop, lose, and pregame contexts are empty.
- **Transitions**: `EnterRound`, `EnterShop`, and `EnterMapMod` accept only that phase's context. A request is applied at the start of the next `Tick` (exit the active phase, then enter the destination). Requesting the phase that is already active does not re-enter. There is no shared session context and no cast.
- **Shop**: the continue button or N enters round with the live runtime config. A map-mod purchase enters map mod with that placement count.
- **Round**: `RoundController` gates casts, evaluates the kill quota, then enters shop.
- **Map mod**: returns to shop when the placement budget is exhausted.
- **GameState**: `GameState.sessionState` carries the current `SessionState` so UI can display the phase.

**Key types**: `SessionState`, `SessionFlowController`, `SessionPhaseBase<TContext>`, `RoundController`, `ShopSessionPhase`, `MapModSessionPhase`.

Session phase enter/exit events and post-simulation frame notifications use the shared generic event bus:

- **Bus**: `SharedGameEventBus` wraps `GenericEventBus<IEvent>`.
- **Events**: `RoundEnterEvent`, `RoundExitEvent`, `ShopEnterEvent`, `ShopExitEvent` in `Assets/Scripts/Data/Shared/SessionPhaseEvents.cs`; `SimulationCompleteEvent` and `SpellCastEvent` in `Assets/Scripts/Systems/`.
- **Unity bridge**: `SharedGameEventReceiver` lets prefabs select a concrete `IEvent` listener via `[SerializeReference]` and wire a `UnityEvent<TEvent>`.

---

## Game loop / rounds

Round-internal phase management by `RoundController`; session-level transitions handled by `SessionFlowController` above.

- **Config**: `GameConfig` (ScriptableObject): authoring asset holds `roundConfigs` + wallet/inventory **templates** (no materials/presentation). Combat visuals serialize on scene/prefab `CombatPresentationDriver`. At session start (and Lose → Retry), `GameConfig.CreateRuntimeCopy` **`Instantiate`s** the whole config plus unique wallet/inventory clones; gameplay reads **`runtimeGameConfig.playerWallet`**, **`playerInventory`**, and round fields from that **one** session clone (`GameConfig.DestroyRuntimeCopy` on teardown / rebuild). `SimulationConfig` on the asset holds gizmos/spawn-rate knobs only — playfield size lives on each `RoundConfig`.
- **RoundConfig**: each entry (`class`) has `spawner`, `killQuotaPercent`, `enemyMoveSpeedMultiplier`, `enemyHealthMultiplier`, and `simulationSize` (`Vector2` width/height). `ResolvePlayfield()` builds sim space as x = 0..width, y = ±height/2. `GameConfig.GetRoundConfig(roundNumber)` is 1-based and clamps to the last list entry. `RoundController` / lab apply it through `CombatSimulationController.ApplyRoundConfig` before `ResetForNewRound`, which sets `GameSimulation` playfield and rebuilds the enemy spatial grid. `GameConfigEditor` duplicates rounds by cloning the spawner object (Unity aliases `[SerializeReference]` when this type is a struct).
- **Per-round quota**: `RoundController` resolves `MinEnemiesKilled` as `ceil(spawnedThisRound × killQuotaPercent / 100)` from `EnemyManager.SpawnedThisRound`. Round success is round `event_count:Kills` >= `MinEnemiesKilled` (`QuotaBasedRoundEndStrategy`).
- **Phase flow**: `Playing` → (loops exhausted) → `AwaitingDespawn` → (no active casts, no pending spawns, no attack entities) → `RoundEnd` → session state machine transitions to `Shop` or `Lose`.
- **Blood tracking**: `DamageEvent.bloodExtracted` (currently `damageDealt + overkillDamage`). Aggregated through the `blood_extracted` telemetry key at all scopes (display/items; not the round-win check).
- **Round end**: `TelemetryAggregator.EndRound()` is called on RoundEnd, then `IRoundEndStrategy.Evaluate` compares round kills to the resolved kill quota.
- **Spell loop cap**: `LoopedSpellCaster` reports `LoopCount`; `RoundController` compares against `SpellLoopsPerRound` (from `GameConfig.maxSpellLoopsPerRound`). Loop mana budget is `GameConfig.totalMana` on the session clone.
- **Round reset**: `GameSimulation.ResetForNewRound()` clears enemies, attack entities, spawner, simulation time, event buffers. `LoopedSpellCaster.Reset()` + `ClearCastState()`. Player placed at right side of simulation zone.
- **Lab**: `LabbingScene` IMGUI prev/next at the top of the screen iterates `roundConfigs`, applies the selected config, resets combat, and re-raises `ServicesRegisteredEvent` so brush spawners rebind.
- **Session start / retry**: `GameManager` replaces `_runtimeGameConfig` via `GameConfig.CreateRuntimeCopy`; `RoundController` receives the clone and uses `gameConfig.playerInventory` for items. Lose → Retry calls `RoundController.SetGameConfig` with the new clone.
- **Placeholders**: Shop = press N to start next round. Lose = press R to retry from round 1.

**Key types**: `GameConfig`, `RoundConfig`, `GameLoopPhase` (enum).

---

## Map modifiers (standalone authoring scene)

- **Scene**: `Assets/Scenes/MapModScene.unity` is a LabScene-derived placement surface driven by `MapModScene`. It owns `GameSimulation` directly: no session state, round events, shop/wallet services, spell inventory, item evaluation, or spell modifications.
- **Rebuild/apply sequence**: `ResetForNewRound` → `FlushSpawnerNow` → `MapModifierApplicator.ApplyMapModifiers` (stable `index` order, yield-then-fast-forward) → normal simulation steps. The active map configuration must use `NoiseSheetEnemySpawner`, so the flush creates the full field and consumes its one-shot spawn before modifiers query enemies.
- **Settle modes**: Replay (round start, rebuild) fast-forwards waits via `CombatSimWaitRunner.Run` so prior placements look like permanent map state. A newly committed placement plays out in `MapModifierController.PlayOutAsync`: each unsatisfied `CombatSimWait` awaits an `AwaitableCompletionSource` that `Tick` completes after `CombatSimWaitRunner.StepOnce` and `SimulationCompleteEvent`. Placement and catalog input stay locked until that `Awaitable` finishes. Session budget-exhaustion waits for that play-out before leaving MapMod. Factories: `OneTick`, `AttackEntitiesDespawned`, `KnockbackSettled`.
- **Runtime contract**: `MapModifierContext` exposes required `AttackEntityManager`, `EnemyManager`, `MapObjectRegistry`, and playfield data. `MapModifier.Apply` yields `CombatSimWait`s. Replay runs each wait to completion before the next modifier; placement play-out awaits one simulation tick per unsatisfied check.
- **Attack-entity modifier**: `AttackEntitySpawnMapModifier` uses a point or directed `IAttackEntityEmitter` to build `AttackEntityBuildContext` with environmental provenance (`spellId = 0`, no `ModificationSet`) and spawn directly through `AttackEntityManager`. Directed emit copies the placement facing onto `AttackEntity.direction` even when authored velocity is zero. Authored `MapModifierSettleStep[]` is yielded after emit (`FreezeMapModifier`: despawn; `KnockBackMapModifier`: despawn then knockback settle).
- **Combine modifier**: `EnemyCombineMapModifier` broadphase-queries a circle, exact-distance filters live slots, sums current/max health into one survivor, moves it to the centroid, tombstones the absorbed enemies, then rebuilds the grid (no wait). Map objects are left in place.
- **Map object modifier**: `MapObjectMapModifier` spawns a permanent circular enemy via `EnemyManager.CreateMapObject` and registers cloned `MapObjectBehavior`s on `MapObjectRegistry`. Placement is point-mode with an authored radius. The click commits only when the circle does not overlap a live enemy circle (`distance < objectRadius + hurtbox.radius`); a blocked preview draws red. Behaviors are `[SerializeReference]` subclasses with `OnHit` and `Tick`. Every X hits casts an authored spell Y times. The first hit from an attack records its id; a `PassThroughDamageHitModifier` then adds flat damage to hits whose attack id is in that set. Every X observed damage casts an authored spell Y times. Casts play through `SpellEmissionHandler` from the object position. Nearest-enemy emitters use `EnemyEmissionTargetProvider` and skip map objects, so a totem aims at a live enemy instead of itself. `Tick` runs every simulation frame so behaviors can act over time. Replay respawns the object after each round reset.
- **Authoring/placement**: `MapModifierDefinition` assets under `Resources/MapModifiers/` are loaded at placement start. Point, two-click directed, and resizable-region controllers map LMB through `SimulationZonePointer`. Directed placement locks the origin on the first click and commits facing (origin toward the second click) on the second click. Committed modifiers are appended with collection-order indices. `MapModifierController` uses one shared `MapModifierUI` prefab for every runtime type.
- **Session visit**: `MapModifierPlacementTicket.OnPurchase` raises `MapModPlacementRequested` with its placement count. `RepositoryShopService` leaves the ticket on the shelf. `ShopSessionPhase` enters `MapMod` with `MapModSessionPhase.Context` built from that count. `MapModSessionPhase` reads the count on enter. `IMapModifierSessionService` only stores placed modifiers so later rounds and visits can replay them.
- **Sample**: `MapFreezeAttackEntity` has a circular hitbox, 0.01 cold damage (required by the current `DamageEvent`-driven ailment pipeline), guaranteed `ApplyFrozenBehavior`, and short expiration. `FreezeMapModifier` places it as a stationary environmental pulse. `MapDirectionalKnockbackEntity` is a stationary 100×20 rect (`HitBoxData.rectDimension.x` along facing) with `KnockbackBehavior.useEntityDirection`, 0.1 physical damage, and a one-frame expiration. `DirectionalKnockbackMapModifier` places it with two-click facing and waits for despawn, then knockback settle. The older circular `KnockBackMapModifier` stays radial.
- **Presentation**: `CombatPresentationDriver.InitializeStandalone` still binds the atlas/debug draw directly. `MapModScene` also registers `IAttackEntityQuery` and `IEnemyQuery` and raises `ServicesRegisteredEvent` so `AttackEntityRenderManager` can bind without a scene reference to the view. `SimulationRectRenderer.SyncFrom` receives the playfield directly instead of a `RoundEnterEvent`.

**Key types**: `MapModScene`, `MapModifier`, `MapModifierApplicator`, `CombatSimWait`, `CombatSimWaitRunner`, `MapModifierDefinition`, `MapModifierPlacementController`, `AttackEntitySpawnMapModifier`, `EnemyCombineMapModifier`, `MapObjectMapModifier`, `MapObjectBehavior`, `MapObjectRegistry`.

---

## Shop system

Shop item definitions, weighted selection, and purchase flow.

- **Data**: `Assets/Scripts/Data/Shop/` (namespace `BridgeOfBlood.Data.Shop`). `ShopItemDefinition` (ScriptableObject, implements `IRandomElement`): display name, description, price, currency type, resell value, rarity, shop item type, weight, and a reference to an `IPurchasable` payload. `ShopConfig` (ScriptableObject): per-`ShopItemType` spawn weights via `ShopItemTypeWeight` entries (also `IRandomElement`). `IPurchasable` interface: `OnPurchase(PurchaseContext)`.
- **Repository**: `ShopRepository` (plain class): loads all `ShopItemDefinition` assets from `Resources/ShopItems/`, groups by `ShopItemType`, exposes `GetAll()` and `PickItem(typeRoll, itemRoll)` for two-step weighted selection (type first, then item within type).
- **Assets**: `Assets/Resources/ShopItems/` holds `ShopItemDefinition` assets for `Resources.LoadAll` discovery.

**Key types**: `ShopItemDefinition`, `ShopConfig`, `ShopRepository`, `IPurchasable`, `PurchaseContext`, `ShopItemType`, `Rarity`, `CurrencyType`.

---

## Inventory transfer (receptacles + occupants)

Runtime inventory is three typed collections plus a session stash, owned by `PlayerInventory` (cloned with the session `GameConfig`).

- **Occupants** (`IInventoryOccupant`): `RuntimeSpell`, `RuntimeGem`, `RuntimeItem`. Occupancy (`OccupancyCount`, `TileSideLength`, `GhostSprite`) only — no drop dispatch.
- **Collections**: typed bags. `SpellCollection.TryInsert` / `TryRemove` take spells; `ItemCollection` takes jokers; `RuntimeSpellGemCollection.TryInsert` enforces `CanApplyToSpell` + free socket; `Stash.TryPlace` is a type-blind grid (default 8×4).
- **UI receptacles** (`IItemReceptacle` on controllers/presenters): `VisitSpell` / `VisitGem` / `VisitItem` own admission and pointer-to-slot. `SpellInventoryController` takes spells; `ItemInventoryController` takes jokers; `SpellGemPresenter` takes gems; `StashCellPresenter` takes any occupant. Dropping a spell on stash unpacks socketed gems, then places the spell.
- **Transfer**: `InventoryTransferCoordinator` (ghost on cursor, drop preview). Protocol: preview `Accept(Commit: false)`, then extract from source and `Accept(Commit: true)`; restore to source if the commit fails.
- **Shop**: gem click-to-target is unchanged. Untargeted gem purchases go to the Stash via `TryPlace`. Jokers go to `ItemCollection`. `InventoryItem` was removed.

**Key types**: `IInventoryOccupant`, `IItemReceptacle`, `ReceptacleDropContext`, `Stash`, `ItemCollection`, `RuntimeSpellGemCollection`, `RuntimeItem`, `RuntimeGem`, `InventoryTransferCoordinator`.

---

## Weighted selection (generic probability)

Reusable probability primitives in `BridgeOfBlood.Data.Shared`.

- **`IRandomElement`**: interface with `float Weight { get; set; }`. Implemented by `ShopItemDefinition`, `ShopConfig.ShopItemTypeWeight`, and any future weighted asset.
- **`WeightedSelection`**: static utility with `Pick`, `TotalWeight`, `Normalize` operating on any `IReadOnlyList<T> where T : IRandomElement`.
- **Editor**: `ProbabilityEditorWindow` (menu: Tools > Bridge of Blood > Probability Editor): folder picker, weight editing, percentage display, normalize button. `ScriptableObjectImplementsDrawer` + `ScriptableObjectImplementsPickerWindow`: filtered asset list for `[ScriptableObjectImplements(typeof(I))]` fields (Unity's object picker cannot filter by interface).

---

## Key data splits

- **Authoring (ScriptableObject)**: `GameConfig`, `PlayerWallet`, `PlayerInventory`, `SpellAuthoringData`, `AttackEntityData`, `EnemyAuthoringData`, `EnemySpawnTable`, `SpawnPattern`, `IdolAuthoringData`, `SpellModificationsTestData`, `SpriteEntityVisual`, `SpriteRenderDatabase`, `ShopItemDefinition`, `ShopConfig`. Lives in project; session uses **`Instantiate`** copies of wallet/inventory templates so templates stay read-only on disk.
- **Runtime (structs / NativeList)**: `AttackEntity`, `Enemy`, `HitEvent`, `DamageEvent`, `DamageNumber`, chain/pierce/expiration/rehit policy structs, `EntityVisual`, `SpriteFrame`, `SpriteInstanceData`, `SpellCastResult`. Simulation-only, no MonoBehaviours in hot path.
- **Enums / shared**: `DamageType`, `SpellAttributeMask`, `Rarity`, `CurrencyType`, `ShopItemType` in `Data/Shared/Enums.cs`. `IRandomElement`, `WeightedSelection` in `Data/Shared/`.

---

## Namespaces

- `BridgeOfBlood.Data.Spells`: spell/modification types, applicator, SpellAuthoringData, ResolvedKeyframe, etc.
- `BridgeOfBlood.Data.Shared`: enums, `GameConfig`, `RoundConfig`, GameContext, snapshot structs (`FrameSnapshot`, `SpellCastSnapshot`, etc.).
- `BridgeOfBlood.Data.Enemies` / `BridgeOfBlood.Data.Idols`: runtime/authoring for enemies and idols.
- `BridgeOfBlood.Data.Inventory`: `PlayerInventory`, `PlayerWallet`, `ItemCollection`, `Stash`, `IInventoryOccupant`.
- `BridgeOfBlood.Data.Shop`: shop item definitions, config, repository, `IPurchasable`.
- Top-level (no namespace): many systems, CombatEvents, AttackEntity*, DamageNumber*, LoopedSpellCaster, SpriteInstancedRenderer, SpriteInstanceBuilder, etc.
