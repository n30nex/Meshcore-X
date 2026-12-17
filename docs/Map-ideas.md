# MeshCore-XCAN map ideas

These are design proposals. The current Windows preview already supports offline areas, four basemaps, last-heard and hop filters, trace paths, terrain profiles and Public packet replay.

## Start with two paths on one map

In **Public → receiver count → Compare paths**, pin the local reception as A and click a Beacon reception to select B. Frame both routes on the same map, with a list beside it.

- Draw shared segments once. Use solid and dashed routes plus A and B labels so the comparison works without colour.
- Mark the last confirmed common relay and the first confirmed split. When a route contains gaps, show the last known points on either side of the gap.
- Show each receiver's arrival time, reported hop count, final-hop SNR and RSSI. Show a clock warning beside the time difference. The receiver clocks may disagree.
- Keep the route list usable offline with only local receptions. Never invent the sender's position from a Public display name.

**Example** — In the simulated Vancouver message, West End heard the packet directly. Surrey Central heard it through Cypress Ridge, Burnaby Hill and Fraser Ridge. Clicking the Surrey path could highlight those three relays while keeping the direct reception visible.

The existing reception view already has the rows and route points. Reuse that snapshot and the map's current bounds. No additional API call, background polling or database migration is needed for this first version.

## What to build next

| Feature | What the operator can do | Data and limits |
| --- | --- | --- |
| Unresolved hop inspector | Click a gap to see its short ID, matching contacts and the reason it could not be placed. | Show duplicate prefixes as candidates. Only confirmed positions go on the route. |
| Regional repeater explorer | Select YVR, YYZ, YUL or another Beacon region before connecting a radio. Filter the map by last advert and open a repeater's history. | Extend the existing regional node query to return validated coordinates. Label the sample limit and keep unlocated repeaters in the list. |
| Recent path activity | Switch between 15 minutes, one hour and 24 hours. Select a link to see distinct observed packets, recording stations and last-heard time. | Start with local RX logs and already downloaded reports. Deduplicate echoes and clearly mark partial samples. Receiver counts cannot establish delivery rate. |
| Antenna comparison | Mark two test intervals and compare the same reporting stations before and after moving an antenna. | Show sample size, common receivers and final-hop signal distributions. Separate direct paths from relayed paths to avoid attributing a remote relay's signal to the antenna. |
| Replay into terrain | Select two adjacent known points and send them to the existing line-of-sight tool. | Show the terrain profile, antenna-height assumptions and estimated Fresnel clearance. Terrain alone cannot establish the actual radio path. |
| Privacy-safe field report | Export a route picture for Discord after reviewing a redacted preview. | Hide exact home and receiver positions, names, full keys and message text by default. Keep map attribution and require explicit sharing. |

## Acceptance checks for the first feature

Exercise direct versus relayed, identical paths, loops, missing positions, colliding prefixes, an unknown origin and receivers in different regions. Verify keyboard navigation, both themes, offline tiles, a region change while the dialog is open and a 200-reception replay. A path must never jump across an unknown hop.
