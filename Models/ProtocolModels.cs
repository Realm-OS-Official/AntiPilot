using System.Text.Json;

namespace AntiPilot.Models;

public enum ControlState
{
    Armed,
    Paused,
    EmergencyStopped
}

public sealed class SafetySettings
{
    public ControlState State { get; set; } = ControlState.Armed;
    public bool AllowMouse { get; set; } = true;
    public bool AllowKeyboard { get; set; } = true;
    public bool AllowScreenshots { get; set; } = true;
    public bool AllowWindowControl { get; set; } = true;
    public bool ShowClickIndicator { get; set; } = true;
    public bool SeparateAiCursor { get; set; } = true;
}

public sealed record MonitorInfoDto(
    int Index,
    string DeviceName,
    bool IsPrimary,
    int X,
    int Y,
    int Width,
    int Height,
    double ScaleFactor);

public sealed record WindowInfoDto(
    long Hwnd,
    string Title,
    string ProcessName,
    int ProcessId,
    int X,
    int Y,
    int Width,
    int Height,
    bool IsMinimized,
    bool IsMaximized,
    bool IsForeground,
    bool? IsElevated);

public sealed record FocusWindowResult(
    bool Succeeded,
    WindowInfoDto Window,
    WindowInfoDto? ActualForegroundWindow,
    bool TargetBlockedByUipi,
    bool AntiPilotIsElevated,
    string? Warning);

public sealed record DesktopStateDto(
    string ControlState,
    bool IsElevated,
    bool SeparateAiCursor,
    bool AllowMouse,
    bool AllowKeyboard,
    bool AllowScreenshots,
    bool AllowWindowControl,
    int CursorX,
    int CursorY,
    int AiCursorX,
    int AiCursorY,
    int VirtualX,
    int VirtualY,
    int VirtualWidth,
    int VirtualHeight,
    WindowInfoDto? ForegroundWindow,
    List<MonitorInfoDto> Monitors);

public sealed record ActionLogEntry(
    DateTime Timestamp,
    string Action,
    string Detail,
    bool Allowed);

public sealed class PipeRequest
{
    public string Action { get; set; } = "";
    public JsonElement Params { get; set; }
}

public sealed class PipeResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public JsonElement? Data { get; set; }
    public string? ImageBase64 { get; set; }
    public string? ImagePath { get; set; }
}
