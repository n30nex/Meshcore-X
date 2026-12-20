# MeshCore-XCAN performance checks

This pass covers the Windows companion, local SQLite queries, Beacon lookups, maps, route replay and radio frame processing. The separately packaged Windows widget was compiled with the solution. It remains outside the XCAN download.

## Local checks

Use .NET 10 and a Release build. These checks use generated records, test doubles and an isolated temporary profile. No companion or personal database is required.

```powershell
dotnet build MeshCore.Windows.sln -c Release
dotnet test tests/MeshCore.Tests -c Release --no-build
dotnet test tests/MC1.Core.Tests -c Release --no-build
dotnet run --project tests/MC1.Windows.Screens -c Release --no-build -- --check-performance
```

The last command checks reaction and delivery updates, unchanged bubble notifications, moving page boundaries, deletion, room refresh, ambiguous repeater prefixes, unknown coordinates, loops and replay seeking. It reports timings and managed allocations on the calling thread. Only correctness is enforced in CI because timings vary with hardware and load.

## Results on the development PC

The baseline is the source tree from `v1.2.0-xcan.1` (main at `448593e`). An identical standalone fixture ran against separate builds of both trees, checking the DLLs against their respective build outputs. Each process warmed up four times then timed 25 iterations. Figures below are medians across three alternating runs with tiered compilation disabled.

| Synthetic operation | Before | After | Managed bytes before → after |
| --- | ---: | ---: | ---: |
| Reload 200 chat bubbles with no changes | 2.80 ms | 2.14 ms | 764,912 → 249,672 |
| Match 800 local receptions to 200 Public messages | 8.84 ms | 6.13 ms | 2,163,361 → 1,202,285 |

Unchanged bubbles emitted zero property or reaction collection notifications across 29 refreshes, down from 112,143. In separate offline map checks, scrubbing through 200 four-point reception routes took 22.30 ms before and 1.24 ms after (median of seven warm runs). A run of 100 marker hit tests over 2,500 synthetic markers took 131.15 ms before and 5.96 ms after. These measure the individual operations. Display frame rate, battery life and live radio latency need physical testing.

## Windows desktop follow-up against XCAN 1.4

The desktop fixture in `--check-performance` seeds 350 contacts, four channels with 5,000 messages each, direct messages, a blocked contact, a draft and unread counts. It also tests pinning, filtering, collapsing sections and archiving a chat. The same workload ran against the 1.4 desktop assemblies from `e2249b0` and the candidate on one Windows PC. Each column reports the median of three alternating Release runs with tiered compilation disabled, four warmups and 25 timed iterations per operation.

| Operation | 1.4 | Candidate | Managed bytes per run on the calling thread |
| --- | ---: | ---: | ---: |
| Refresh 16 unchanged chat rows | 4.46 ms | 1.45 ms | 358,251 → 73,081 |
| Search for a common word | 6.27 ms | 3.36 ms | 465,494 → 232,968 |
| Search for a missing word | 79.43 ms | 57.74 ms | 4,759,769 → 2,142,480 |

The two chat collections emitted 1,044 change events in 1.4 and zero in the candidate across 29 identical refreshes. The map test queues 128 tile completions before one UI dispatch, verifies unrelated viewports ignore them and checks that higher-resolution tiles replace placeholders. The workspace suite covers hidden pages and a burst of 500 startup notifications. These are offline checks. Frame rates, working set and live Bluetooth latency were outside this benchmark.

For a separate Windows test profile, add `-p:PerformancePreview=true` to the publish command. This build uses `MeshCore-XCAN-PerformancePreview` for its data and single-instance routing. The standard build keeps the original profile.

## Resource and upgrade behaviour

- SQLite schema 4 adds four partial indexes in a transaction. Existing messages and RX rows remain intact. The first open after upgrade spends time and disk space building indexes. Tests cover older schemas, tied timestamps, retention and radio isolation.
- A local matching batch authenticates each distinct payload once. Each reception still needs valid path metadata and a matching sender time. The decoded packet lookup is discarded after the batch.
- One successful public receiver directory is held per regional service for up to two minutes. Switching regions creates a new service. Failed and empty lookups remain retryable.
- The inline image cache retains at most 96 completed entries and an estimated 48 MiB of decoded pixels. A visible bubble can keep an image alive after eviction. The disk cache is separate.
- Automatic chat history growth stops at 5,000 messages. Loading older messages explicitly remains available.
- Missing and ambiguous locations stay unresolved. The new map proposals are in [Map ideas](Map-ideas.md).

Before a release, exercise a busy Public channel with a physical radio, disconnect and reconnect over each supported transport, and check rapid pan, replay and offline operation on a lower-powered Windows PC.
