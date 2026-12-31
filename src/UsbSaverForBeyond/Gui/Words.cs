using System.Runtime.InteropServices;

namespace UsbSaverForBeyond;

/// <summary>The screen is written in Japanese; every other Windows language gets English.</summary>
internal static partial class Words
{
    private const int JapaneseId = 0x11;

    /// <summary>The tests set this. Read once, when the screen is built.</summary>
    internal static bool Japanese { get; set; } = (GetUserDefaultUILanguage() & 0x3ff) == JapaneseId;

    /// <summary>Text for the screen. A missing translation throws, so the tests find it.</summary>
    public static string T(string japanese) => Japanese ? japanese : English[japanese];

    /// <summary>For texts with a value inside, and for those that differ by place.</summary>
    public static string T(string japanese, string english) => Japanese ? japanese : english;

    // .NET runs with the invariant culture here, so ask Windows.
    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();

    private static readonly Dictionary<string, string> English = new()
    {
        ["不明"] = "n/a",
        ["切替中"] = "Switching",
        ["操作不可"] = "Failed",
        ["未接続"] = "Not connected",
        ["未登録"] = "Not set up",
        ["待機中"] = "Standby",
        ["他アプリ"] = "Other app",
        ["離席"] = "AFK",
        ["オン"] = "On",
        ["基板温度"] = "Board temp",
        ["ファン"] = "Fan",
        ["自動"] = "Auto",
        ["手動"] = "Manual",
        ["フェイスカメラ"] = "Face camera",
        ["登録（PC で管理者の許可）"] = "Set up (admin on PC)",
        ["アイカメラ"] = "Eye camera",
        ["登録（視線 約10秒停止）"] = "Set up (gaze stops ~10 s)",
        ["トラッキング欠け"] = "Tracking loss",
        ["他の人"] = "Others",
        ["フレーム落ち"] = "Frame drops",
        ["マイク"] = "Mic",
        ["フレーム落ちの原因"] = "Drop cause",
        ["解除"] = "Remove",
        ["自動制御"] = "Automatic",
        ["アプリ設定"] = "App settings",
        ["ファン条件"] = "Fan rules",
        ["通常"] = "Normal",
        ["高温予測"] = "Heat forecast",
        ["マイク不使用"] = "Mic not in use",
        ["ミュート"] = "Muted",
        ["移動中"] = "Loading",
        ["VRChat 停止中"] = "VRChat closed",
        ["無人"] = "Alone",
        ["判定時間"] = "Wait time",
        ["ファン強化"] = "Fan boost",
        ["過負荷"] = "Overload",
        ["最短停止時間"] = "Minimum off time",
        ["起動"] = "Startup",
        ["SteamVR 連動起動"] = "Start with SteamVR",
        ["タスクトレイ内起動"] = "Start in the tray",
        ["カメラ"] = "Camera",
        ["フェイスカメラ連携"] = "Face camera link",
        ["アイカメラ連携"] = "Eye camera link",
        ["更新"] = "Update",
        ["新バージョン"] = "New version",
        ["初期化"] = "Reset",
        ["全設定"] = "All settings",
        ["カメラ停止"] = "Cameras off",
        ["フェイス"] = "Face",
        ["アイ"] = "Eye",
        ["処理中"] = "Working",
        ["再試行"] = "Retry",
        ["確定"] = "Confirm",
        ["不要"] = "Not needed",
        ["登録済"] = "Set up",
        ["高温"] = "Heat",
        ["欠け"] = "Tracking",
        ["原因判定"] = "Testing",
        ["判定中"] = "Testing",
        ["カメラの疑い"] = "Camera?",
        ["カメラ以外"] = "Not the camera",
        ["表示"] = "Open",
        ["終了"] = "Quit",
    };
}
