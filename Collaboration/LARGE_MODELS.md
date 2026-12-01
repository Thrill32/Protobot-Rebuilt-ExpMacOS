# Custom-model limits for collaboration

The default is **128 MiB per encoded custom model** and **128 MiB of retained encoded geometry per room**. Encoded size is the JSON geometry posted to the helper, including imported appearance. It can be larger than the source OBJ, STL or GLB. An administrator can change either encoded limit for one existing room after installing a helper that supports room limits.

## Inspect or change a managed room

Stop the selected server profile with Ctrl+C or stop its service. Use its installed launcher and the existing private `admin.json`. The example uses the **cad-server** profile and a state directory at `/var/lib/protobot-collab/team-state`. Substitute the state path and service name used on your host.

```sh
./collab-tools/protobot-collab room-limits --profile cad-server --room team-cad \
  --admin-file /var/lib/protobot-collab/team-state/data/admin.json

./collab-tools/protobot-collab room-limits --profile cad-server --room team-cad \
  --admin-file /var/lib/protobot-collab/team-state/data/admin.json \
  --model-mib 192 --retained-mib 256
```

Supply just `--retained-mib 192` to raise total capacity while using the room’s current model limit. Omit both options to show the effective limits in bytes. Both options accept whole MiB. A protected admin file is required for inspection and changes. Keep the credential inside that file with mode 0600 on Unix or an operator-only ACL on Windows.

Start the same profile again using its usual **`protobot-collab start --profile cad-server`** command and listener options, or restart its service. Clients negotiate the limits when they join or reconnect. Later changes use the same command and restart with the same binaries. For a manually configured registry, use `--config /path/to/server.json` in place of `--profile cad-server`.

Overrides persist in the room database and travel with an offline backup and restore. An override writes SQLite and backup version 5 so older helpers refuse a database whose policy they cannot enforce. It preserves the existing room identity, geometry hashes, membership and undo history. Retain a private stopped-server backup before the initial helper update if you need to run an older release again. A portable project export carries project content. A newly created room starts at the defaults, so to seed a larger portable project, create an empty room, set its limits offline, restart, then replace the room project.

## Budgets

| Resource | Effective bound |
| --- | --- |
| One encoded model | 128 MiB by default, configurable through 256 MiB |
| Retained encoded geometry in one room | 128 MiB by default, configurable through 256 MiB |
| Unique decoded geometry cost per room and client | 128 MiB |
| Live custom-model instance cost per room | 128 MiB |
| Unused uploads per room | Up to 16 assets and at most the room’s encoded per-model limit |
| Distinct stored assets per room | 256 |
| Loaded geometry across one helper process | 512 MiB retained encoded, 256 MiB decoded cost, 256 MiB live-instance cost |
| Concurrent transfers | Up to two per process, one asset transfer per room |
| Source import | 64 MiB, up to 500,000 triangles and 1,500,000 vertices |

The model limit must fit inside the retained limit. The helper refuses reductions that would strand stored models, retained bytes or existing unused uploads. Geometry referenced by past edits stays charged to the room for undo and redo. Copying a model reuses its encoded geometry hash. Each live instance adds its own instance cost. Model and retained overrides leave the decoded and live-instance budgets at their fixed values. The process-wide caps still apply when several rooms have spare individual capacity.

Updated clients check the applicable budget and report the size, limit and available capacity when they can calculate it before an upload or edit. The helper validates current usage at publication, including concurrent uploads. Previous clients with the 64 MiB transfer capability may join only rooms configured at or below 64 MiB for both model and retained bytes. Rooms with higher settings return `geometry-limits-client-required` before admitting or resuming that client. This also protects an older client from subsequent edits in an initially small room. Updated players can still negotiate the 64 MiB or original 8 MiB limit with compatible older helpers.

## Raspberry Pi memory

The limits measure logical geometry costs. A Pi also needs RAM for the runtime, SQLite and its page cache, request buffers, canonical encoding and validation, editing history and other services on the host. A new upload can temporarily hold incoming JSON, decoded data and normalized JSON at once. Replacement and startup can validate a candidate while prior geometry is loaded. Simultaneous transfers in two rooms compound those peaks. Increasing the limits also raises the amount each participating computer may need to download and keep while building meshes.

Set each limit to the smallest value your room needs. On a Pi with limited RAM, exercise a representative upload, late join and restart before raising multiple rooms. Compare the server report’s measured working set with its logical retained, decoded and live-instance costs. Check memory pressure and out-of-memory events on the host. A tight live-instance or process-wide budget can still refuse a project after increasing the encoded limits. The override and restart were exercised on macOS. Pi peak memory at the higher ceilings remains unmeasured.

## November 18, 2026 validation for the prior 64 MiB release

Evidence is retained under ignored `Collaboration/artifacts/custom-model-limits/`. All profiles, source files, room stores and saves are disposable. Earlier upgrade and false-success-fix artifacts remain preserved.

- Focused .NET check: **14 assertions passed**, using the production OBJ/STL parser linked into the lab. It reads a real 16.3 MB binary STL, verifies encoded size beyond 32 MiB, authenticated upload/reference creation across WebSocket and long polling, a joining editor's leased edit, same-membership reconnect after source deletion and SQLite restart. It also checks missing/unsupported capability fields and explicit legacy-client refusal.
- Full collaboration lab: **1,630 assertions passed**, ten clients across WebSocket, long polling and short polling, including original 0.7/0.8/0.9 helper fixtures, authority/quotas, failed storage writes, history, backup/restore, recovery and larger-model checks.
- Rendered two-player CLI and in-app Host/Join runs: small OBJ/STL imports plus one 16.3 MB STL import from each role produce **six instances / three immutable geometry assets**. Both large instances are selected, edited and saved; all clients converge at **revision 12** after the six edits. Geometry and poses survive reconnect, source-independent `.pbb` reload and, for the CLI run, a durable server restart. Both clients reload their own CLI saves.
- A valid 500,000-triangle source whose encoding exceeds 64 MiB is rejected before mesh creation/upload, preserving accepted hash, revision, assets and scene count. The actual negotiated limit is visible in the error.
- A rendered run against the retained original helper keeps its real 8 MiB limit, imports the small models, honestly refuses the precision STL, and preserves save/reload/reconnect. Actual old-player/new-helper admission is checked separately against read-only membership diagnostics.
- Focused Unity Mono serialization and existing collaboration core, connection, recovery and UI checks run with fresh profiles. Mac arm64 and Windows x64 players plus four native helper distributions are rebuilt separately. Final catalogs, helper inventories and Mac signatures are checked.

The import harness invokes the real File-menu, units/Choose, asynchronous callback, parser, upload, accepted transaction, materialization, G confirmation and save/open paths in independent players. Only the OS picker is substituted. Native focus, the original VEX file, Pi execution and Windows/Linux runtime execution remain field checks. See `verification.json` for final per-check and artifact identities; failed harness attempts are retained separately.

### Prior release artifacts

The prior 64 MiB artifacts are under **`Collaboration/artifacts/custom-model-limits/`**:

- Mac: `players/Protobot.app`.
- Windows: the complete `players/Windows/` directory.
- Pi with a 64-bit ARM Linux OS: the complete `helpers/linux-arm64/` directory. Keep its runtime files together; the executable alone is insufficient.
- Other helpers: `helpers/osx-arm64`, `helpers/win-x64`, `helpers/linux-x64`.

For an existing room with the original upgrade catalog, use **`Launch existing room.command`** (Mac) or `Launch existing room.cmd` (Windows). They pass a preserved original catalog through the established `--collab-catalog` option. Join and credentials remain explicit. The helper loads an existing room's stored catalog; do not recreate or reinitialize its data directory to update it.

The [installation update workflow](INSTALLATION.md) applies to later releases. The commands below reproduce the earlier fixtures.

To rerun the focused regression from `Collaboration`, use the pinned SDK and a rebuilt lab:

```sh
DOTNET_HOST_PATH=/absolute/path/to/dotnet /absolute/path/to/dotnet \
  tools/Lab/bin/Debug/net10.0/protobot-collab-lab.dll --large-model-only
```

To rerun the rendered CLI workflow from the repository root, choose a new output directory:

```sh
python3 Collaboration/tools/check-custom-model-players.py \
  --player Collaboration/artifacts/custom-model-limits/players/Protobot.app \
  --cli Collaboration/artifacts/custom-model-limits/helpers/osx-arm64/protobot-collab \
  --catalog Collaboration/artifacts/unity-6000.6.9f1/osx-arm64/catalog.json \
  --output /private/tmp/protobot-large-models-new-run
```
