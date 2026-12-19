namespace MC1.Windows.ViewModels;

/// <summary>Shared explanations for the same readings across companion, remote node and packet views.</summary>
public static class RadioHints
{
    public const string Snr = "Signal-to-noise ratio in dB. Higher means a clearer signal. LoRa can decode some packets even below 0 dB.";
    public const string Rssi = "Received signal strength in dBm. A reading closer to zero means a stronger signal at the receiver.";
    public const string Noise = "Background radio energy in dBm. A more negative value means a quieter channel.";
    public const string Signal = "Last received packet. RSSI measures signal strength in dBm. SNR compares the signal with noise in dB.";
    public const string SignalChart = "Compare background noise with received signal strength. Both use dBm. Higher values mean more power.";
    public const string Hops = "Number of repeater entries in the packet path. Zero means no repeater is listed. A dash means unknown.";
    public const string Route = "Flood packets can spread through nearby repeaters. Direct packets follow a chosen path, which can also include repeaters.";
    public const string HopId = "A short repeater identifier. Several nodes can share it, so a name along the path can be uncertain.";
    public const string Region = "Flood scope carried by the packet. Your Beacon region separately filters online data.";
    public const string Repeats = "Copies of your transmission heard back by your radio. This count does not confirm delivery to other users.";
    public const string Battery = "Voltage reported by the radio. Battery percentage is estimated from a discharge curve.";
    public const string Airtime = "Time spent transmitting (TX) and receiving (RX) packets, in that order.";
    public const string Preset = "Frequency, bandwidth, spreading factor and coding rate should match the local mesh.";
    public const string Frequency = "Centre frequency in MHz. Choose the frequency used by nearby nodes.";
    public const string Bandwidth = "Bandwidth (BW) in kHz. Wider channels carry data faster at the same spreading factor.";
    public const string SpreadingFactor = "Spreading factor (SF). Higher values help receive weaker signals but take more airtime.";
    public const string CodingRate = "Coding rate (CR). A higher denominator adds more error correction and uses more airtime.";
    public const string TxPower = "Transmit power in dBm. Higher power uses more battery and only affects the outgoing signal.";
    public const string AutoAddHops = "Only add contacts heard within this many repeater hops. Zero allows any distance in hops.";
    public const string PathHashSize = "Longer repeater identifiers reduce ambiguous matches but leave fewer bytes for the path.";
    public const string ZeroHop = "A local announcement for nearby radios. Repeaters do not forward it.";
    public const string FloodAdvert = "A node announcement that repeaters can forward across the mesh.";
}
