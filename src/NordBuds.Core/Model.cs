namespace NordBuds.Core;

/// <summary>Values are the one-byte mode masks the Nord Buds 3 Pro accept and report.</summary>
public enum AncMode : byte
{
    Unknown = 0,
    Off = 0x01,
    /// <summary>Write only: noise cancelling at the level used last.</summary>
    On = 0x02,
    Transparency = 0x04,
    Max = 0x10,
    Moderate = 0x20,
    Mild = 0x40,
    Smart = 0x80,
}

public enum Eq : byte { Unknown = 0, Balanced = 3, ClearVocals = 4, Bass = 5 }

public enum Feature : byte { WearDetection = 0x04, GameMode = 0x06, DualConnection = 0x11, BassWave = 0x1D }

public enum Side : byte { Left = 1, Right = 2, Case = 3 }

public enum TapGesture : byte { Single = 1, Double = 2, Triple = 3, Hold = 4, LongHold = 6 }

public enum TapAction : byte
{
    None = 0x00, PlayPause = 0x01, VoiceAssistant = 0x03, Previous = 0x05, Next = 0x06,
    NoiseControl = 0x08, VolumeUp = 0x0B, VolumeDown = 0x0C, GameMode = 0x11,
}

public sealed record GestureEntry(byte Device, byte Button, byte Act, byte Function);

public sealed record Battery(int Level, bool Charging);

public static class Labels
{
    public static bool IsNoiseCancelling(this AncMode m) =>
        m is AncMode.On or AncMode.Max or AncMode.Moderate or AncMode.Mild or AncMode.Smart;

    public static string Label(this AncMode m) => m switch
    {
        AncMode.Off => "Off",
        AncMode.On => "Noise cancelling",
        AncMode.Transparency => "Transparency",
        AncMode.Max => "Noise cancelling, max",
        AncMode.Moderate => "Noise cancelling, moderate",
        AncMode.Mild => "Noise cancelling, mild",
        AncMode.Smart => "Noise cancelling, smart",
        _ => "Unknown",
    };

    public static string Label(this TapAction a) => a switch
    {
        TapAction.PlayPause => "Play / pause",
        TapAction.VoiceAssistant => "Voice assistant",
        TapAction.Previous => "Previous track",
        TapAction.Next => "Next track",
        TapAction.NoiseControl => "Noise control",
        TapAction.VolumeUp => "Volume up",
        TapAction.VolumeDown => "Volume down",
        TapAction.GameMode => "Game mode",
        TapAction.None => "Nothing",
        _ => $"0x{(byte)a:X2}",
    };

    /// <summary>Actions the Nord Buds 3 Pro offer for each gesture (the hold is left to noise control).</summary>
    public static IReadOnlyList<TapAction> Options(this TapGesture g) => g switch
    {
        TapGesture.Single => [TapAction.None, TapAction.PlayPause],
        TapGesture.Double => [TapAction.None, TapAction.PlayPause, TapAction.Previous, TapAction.Next, TapAction.VoiceAssistant, TapAction.GameMode],
        TapGesture.Triple => [TapAction.None, TapAction.Previous, TapAction.Next, TapAction.VoiceAssistant, TapAction.GameMode],
        TapGesture.LongHold => [TapAction.None, TapAction.VolumeUp, TapAction.VolumeDown],
        _ => [],
    };
}
