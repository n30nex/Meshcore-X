# MeshCore-XCAN Map Lab

Map Lab is an opt-in Windows build for testing. Pass `-p:MapLab=true` to the build or publish command. This changes the product title, application data directory, activation pipe and single-instance mutex. The normal build still uses the regular XCAN profile. The flag never imports data. Keep personal data outside the repository and any distributable archive.

## Try an existing Public packet

In Public, choose **Find A/B** to open a loaded message with at least two local arrivals. It favours a pair with adjacent relay positions. For a specific message, choose its receiver count or **Local paths**. Older packets without a verifiable RX match cannot be compared. Recent Beacon reports may add more receivers.

1. **A/B map** lets you compare arrival times, hop sequences and final-hop signal. Pick two arrivals in the dropdowns or use **Compare as B** on a reception. Full-key matches identify shared relays. Unknown steps interrupt a route. Unverified local estimates are off by default.
2. **Hops & terrain** identifies unknown short hashes, lists local repeater candidates and flags collisions. Check a candidate against Beacon before relying on it.
3. **Check terrain** uses the selected adjacent positions, heights, frequency and the line-of-sight tool's refraction setting. The request sends sampled coordinates to Open-Meteo only after you choose to run it. Terrain and Fresnel clearance are estimates.
4. **Preview Discord PNG** opens a separate schematic with hop counts and temporary relay numbers. Optionally add a rounded time difference. Review the pattern before saving. Sharing is manual.

## Start from Map

5. **RX heatmap** shows the last 15 minutes, hour, day or week. End the interval at the last saved reception to explore older data. **Relay links** shows observed directions and distinct packet counts from mapped flood paths. Missing positions interrupt links. A busy repeater does not establish coverage.
6. **Antenna A/B** compares two local time windows. Enter the actual changeover times and compare the same stations. Distinguish direct adverts from relayed traffic. Differences in traffic, position and logging can affect results.
7. **Regions** browses the public Beacon directory without changing the home IATA or radio. Filter recent or unlocated nodes. The sample is limited to 800 repeaters per region.
8. **Repeater details** opens a selected repeater's adverts, regional reports, neighbour count and local RX evidence when available. Short identifiers may be shared by several repeaters.

Map also offers **Hops & terrain** for a selected path or up to 40 distinct routes from the last 256 local RX entries. Direct source routes are excluded from this history because their remaining instructions are not evidence of past relays.

## Verification

Build the solution with the test flag, run both test projects, then run the synthetic desktop checks with `dotnet run --project tests/MC1.Windows.Screens -c Release -p:MapLab=true -- --check-performance`. Exercise an offline conversation as well as a public region. Check that switching paths clears terrain results and the anonymous preview excludes labels and coordinates.
