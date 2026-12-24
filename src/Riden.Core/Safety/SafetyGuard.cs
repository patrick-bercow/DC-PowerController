namespace Riden.Core.Safety;

/// <summary>User-configurable software guardrails applied before output is enabled.</summary>
public sealed class SafetySettings
{
    public double MaxVoltageVolts { get; set; } = 61.0;
    public double MaxCurrentAmps { get; set; } = 12.1;
    /// <summary>0 disables the power limit.</summary>
    public double MaxPowerWatts { get; set; } = 0;
    /// <summary>0 disables the continuous-on timeout.</summary>
    public double MaxContinuousOnMinutes { get; set; } = 0;
    public bool SoftStartEnabled { get; set; }
    public int SoftStartDurationMs { get; set; } = 500;
    /// <summary>Best-effort output-off when disconnecting or exiting, and an emergency attempt after a telemetry watchdog timeout.</summary>
    public bool AutoOutputOffOnDisconnect { get; set; } = true;
    public bool CheckInputHeadroom { get; set; } = true;
}

public sealed record SafetyViolation(string Code, string Message);

public static class SafetyGuard
{
    public static IReadOnlyList<SafetyViolation> Evaluate(
        SafetySettings settings, double setVoltage, double setCurrent, double inputVoltage = 0)
    {
        var violations = new List<SafetyViolation>();
        if (setVoltage < 0 || setCurrent < 0)
            violations.Add(new("negative-setpoint", "目标电压或电流不能为负数。"));
        if (setVoltage > settings.MaxVoltageVolts + 1e-6)
            violations.Add(new("voltage-limit",
                $"目标电压 {setVoltage:0.###} V 超过安全上限 {settings.MaxVoltageVolts:0.###} V。"));
        if (setCurrent > settings.MaxCurrentAmps + 1e-6)
            violations.Add(new("current-limit",
                $"目标电流 {setCurrent:0.####} A 超过安全上限 {settings.MaxCurrentAmps:0.####} A。"));

        var apparentPower = setVoltage * setCurrent;
        if (settings.MaxPowerWatts > 0 && apparentPower > settings.MaxPowerWatts + 1e-6)
            violations.Add(new("power-limit",
                $"目标功率 {apparentPower:0.###} W 超过安全上限 {settings.MaxPowerWatts:0.###} W。"));

        if (settings.CheckInputHeadroom && inputVoltage > 1.0)
        {
            var headroomLimit = inputVoltage - 1.0;
            if (setVoltage > headroomLimit + 0.011)
                violations.Add(new("input-headroom",
                    $"目标电压 {setVoltage:0.###} V 超过输入电压 {inputVoltage:0.##} V 的安全余量（最高 {headroomLimit:0.###} V）。"));
        }

        return violations;
    }

    public static string Summarize(SafetySettings s)
    {
        var power = s.MaxPowerWatts > 0 ? $"{s.MaxPowerWatts:0.#} W" : "不限";
        var time = s.MaxContinuousOnMinutes > 0 ? $"{s.MaxContinuousOnMinutes:0.#} 分钟" : "不限";
        return $"V≤{s.MaxVoltageVolts:0.###} V · I≤{s.MaxCurrentAmps:0.####} A · P≤{power} · 连续输出≤{time}";
    }
}
