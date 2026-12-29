namespace MC1.Windows.Services;

public sealed record AppearancePalette(string Id, string Name, string Background, string Surface,
    string Raised, string Border, string Primary, string Secondary, string Text, string Normal,
    string Success, string Warning, string Danger, bool IsLight = false);

public static partial class Appearance
{
    // Local swatches from https://live.meshcore.ca/themes.json. Theme changes and startup
    // work without internet. This is colour data only, no remote styles or scripts.
    public static IReadOnlyList<AppearancePalette> Palettes { get; } = Array.AsReadOnly<AppearancePalette>(
    [
        new("aurora", "Canadaverse Aurora", "#061314", "#0C2023", "#132D30", "#28474A", "#65EACF", "#BBFA79", "#F0FFFA", "#B0CCCC", "#94ECB5", "#FAD474", "#FF758B"),
        new("classic", "Classic", "#0B121B", "#101A26", "#132136", "#354866", "#53E1CE", "#A9BAFF", "#F1F6FC", "#CBD8EC", "#52CC9D", "#FFCB72", "#E5484D"),
        new("neutral-blue", "Neutral Blue", "#09090B", "#111114", "#1A1A1F", "#27272A", "#3B82F6", "#A78BFA", "#FAFAFA", "#A1A1AA", "#22C55E", "#EAB308", "#EF4444"),
        new("arctic", "Arctic", "#0A0E18", "#101624", "#182030", "#1E2C44", "#38BDF8", "#C084FC", "#F0F4FA", "#A4B4CC", "#34D399", "#FCD34D", "#FB7185"),
        new("amber", "Amber", "#0C0A09", "#1C1917", "#292524", "#292524", "#F59E0B", "#4ADE80", "#FAFAF9", "#D6D3D1", "#4ADE80", "#FBBF24", "#EF4444"),
        new("charcoal-white", "Charcoal White", "#161616", "#1E1E1E", "#282828", "#333333", "#FFFFFF", "#3B82F6", "#FFFFFF", "#B0B0B0", "#22C55E", "#EAB308", "#EF4444"),
        new("command", "Command", "#0C0A10", "#14111A", "#1E1A26", "#2A2434", "#E85D75", "#8B9FE8", "#F0ECF4", "#B4AACC", "#5AD8A6", "#F0C674", "#FF6B6B"),
        new("cyberpunk", "Cyberpunk", "#0C0A14", "#13101E", "#1A1628", "#2A2440", "#00F0FF", "#FF2E97", "#EAE6F5", "#9E96B8", "#39FF14", "#FFE744", "#FF3030"),
        new("earth", "Earth", "#110E0A", "#1A1610", "#26211A", "#302A20", "#D4915C", "#7DD3A8", "#F0E8DA", "#C4B8A4", "#7DD3A8", "#F0C674", "#E57373"),
        new("electric-lime", "Electric Lime", "#0A0C08", "#121410", "#1C1E18", "#282C22", "#B8E636", "#36C4E6", "#EEF0E8", "#B0B8A0", "#4ADE80", "#FFD166", "#FF6B6B"),
        new("indigo-clean", "Indigo Clean", "#0B0B14", "#12121C", "#1A1A28", "#252536", "#6366F1", "#06B6D4", "#F8F8FC", "#A0A0B8", "#10B981", "#F59E0B", "#F43F5E"),
        new("midnight-gold", "Midnight Gold", "#07081A", "#0E1030", "#181C48", "#1E2254", "#E2B340", "#60A5FA", "#F0ECE0", "#B8B2A0", "#4ADE80", "#FBBF24", "#F87171"),
        new("phosphor", "Phosphor", "#030712", "#0A1628", "#14243D", "#14243D", "#4ADE80", "#22D3EE", "#DCFCE7", "#A7D8B4", "#4ADE80", "#FDE047", "#F87171"),
        new("radar", "Radar", "#0B1118", "#111921", "#1A242E", "#243040", "#3EE08F", "#5CC8E4", "#EAF0F4", "#B0BEC5", "#3EE08F", "#FFD166", "#FF6B6B"),
        new("signal-orange", "Signal Orange", "#08101C", "#0E1828", "#162236", "#1E3050", "#FF8C42", "#64B5F6", "#ECF0F8", "#A8B8CC", "#66DE93", "#FFE066", "#FF6B6B"),
        new("slate-rose", "Slate Rose", "#0F0F14", "#18181F", "#24242E", "#2A2A36", "#F472B6", "#A78BFA", "#F0EEF4", "#B8B4C4", "#4ADE80", "#FBBF24", "#F87171"),
        new("synthwave", "Synthwave", "#0E0816", "#160E22", "#201630", "#2C2040", "#FF6EC7", "#00E5FF", "#F4ECFF", "#B8A8D8", "#5AE8B6", "#FFD54F", "#FF5C5C"),
        new("teal", "Teal", "#0A0F0F", "#111B1B", "#1A2727", "#1A2727", "#14B8A6", "#E87A41", "#E2F0F0", "#B0CECE", "#4ADE80", "#FBBF24", "#EF4444"),
        new("meshmapper_dark", "MeshMapper Dark", "#121212", "#1E1E1E", "#2A2A2A", "#333333", "#00D2FF", "#4A9EFF", "#FFFFFF", "#E0E0E0", "#28A745", "#FFC107", "#DC3545"),
        new("meshmapper_light", "MeshMapper Light", "#F4F4F9", "#FFFFFF", "#FFFFFF", "#DDDDDD", "#007A94", "#0062CC", "#1A1A1A", "#333333", "#1E7E34", "#9A6A00", "#C82333", true),
    ]);
}
