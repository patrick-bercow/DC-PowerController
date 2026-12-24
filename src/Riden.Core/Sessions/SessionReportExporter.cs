using System.Globalization;
using System.Net;
using System.Text;
using Riden.Core.Models;

namespace Riden.Core.Sessions;

public static class SessionReportExporter
{
    public static void WriteHtml(TextWriter writer, SessionRecord session)
        => writer.Write(BuildHtml(session));

    public static string BuildHtml(SessionRecord session)
    {
        var stats = SessionStatisticsCalculator.Calculate(session);
        var sb = new StringBuilder(32_768);
        var culture = CultureInfo.InvariantCulture;
        sb.AppendLine("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append("<title>").Append(E(session.Name)).AppendLine(" · DC Power Controller 报告</title>");
        sb.AppendLine("""
            <style>
            :root{--ink:#0f172a;--body:#334155;--muted:#64748b;--line:#e2e8f0;--bg:#f3f5fa;--card:#fff;--accent:#2563eb;--amber:#d97706;--red:#dc2626;--green:#0d9488}
            *{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--body);font:14px/1.55 "Segoe UI","Microsoft YaHei",sans-serif}
            .wrap{max-width:1120px;margin:0 auto;padding:38px 28px 60px}.hero{background:#0b1728;color:#f1f5f9;border-radius:18px;padding:28px 30px}
            .hero small{color:#93c5fd;letter-spacing:.08em;font-weight:600}.hero h1{font-size:27px;line-height:1.25;margin:8px 0 6px;color:#fff}
            .hero p{margin:0;color:#94a3b8}.meta{display:grid;grid-template-columns:repeat(4,1fr);gap:10px;margin-top:18px}
            .meta div{background:#ffffff10;border:1px solid #ffffff1f;border-radius:10px;padding:9px 12px}.meta b{display:block;color:#e2e8f0}
            .cards{display:grid;grid-template-columns:repeat(6,1fr);gap:12px;margin:18px 0}.card{background:var(--card);border:1px solid var(--line);border-radius:13px;padding:14px 15px}
            .card span{display:block;color:var(--muted);font-size:12px}.card strong{display:block;color:var(--ink);font-size:22px;line-height:1.3;margin-top:4px;font-weight:650}
            section{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:20px 22px;margin-top:16px}h2{margin:0 0 12px;color:var(--ink);font-size:17px}
            table{border-collapse:collapse;width:100%;font-size:12.5px}th{text-align:left;color:var(--muted);font-weight:600;background:#f8fafd;border-bottom:1px solid var(--line);padding:8px 9px;position:sticky;top:0}
            td{border-bottom:1px solid #eef2f7;padding:7px 9px;font-variant-numeric:tabular-nums}tr:last-child td{border-bottom:0}
            .scroll{max-height:520px;overflow:auto;border:1px solid var(--line);border-radius:9px}.two{display:grid;grid-template-columns:1.05fr .95fr;gap:18px}
            .kv{display:grid;grid-template-columns:120px 1fr;gap:6px 12px}.kv dt{color:var(--muted)}.kv dd{margin:0;color:var(--ink);word-break:break-word}
            .pill{display:inline-block;padding:2px 8px;border-radius:10px;background:#eaf2ff;color:var(--accent);font-size:12px}
            .chart{width:100%;height:auto;background:#f8fafd;border:1px solid var(--line);border-radius:10px}.legend{display:flex;gap:18px;color:var(--muted);font-size:12px;margin-top:7px}
            .dot{display:inline-block;width:8px;height:8px;border-radius:50%;margin-right:5px}.foot{color:var(--muted);font-size:12px;margin-top:20px}
            @media(max-width:800px){.cards{grid-template-columns:repeat(3,1fr)}.meta{grid-template-columns:repeat(2,1fr)}.two{grid-template-columns:1fr}}
            @media print{body{background:#fff}.wrap{padding:0}.card,section,.hero{box-shadow:none;break-inside:avoid}.scroll{max-height:none;overflow:visible}}
            </style>
            """);
        sb.AppendLine("</head><body><div class=\"wrap\">");
        sb.Append("<div class=\"hero\"><small>DC POWER CONTROLLER · SESSION REPORT</small><h1>")
            .Append(E(string.IsNullOrWhiteSpace(session.Name) ? "未命名会话" : session.Name)).Append("</h1><p>")
            .Append(E($"{session.DeviceName} · 序列号 {session.SerialNumber} · 固件 {session.Firmware}")).AppendLine("</p>");
        sb.AppendLine("<div class=\"meta\">");
        AppendMeta(sb, "开始时间", session.StartedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", culture));
        AppendMeta(sb, "结束时间", session.EndedAt?.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", culture) ?? "未结束");
        AppendMeta(sb, "操作员", string.IsNullOrWhiteSpace(session.Operator) ? "—" : session.Operator);
        AppendMeta(sb, "标签", string.IsNullOrWhiteSpace(session.Tags) ? "—" : session.Tags);
        sb.AppendLine("</div></div>");

        sb.AppendLine("<div class=\"cards\">");
        AppendCard(sb, "持续时长", FormatDuration(stats.DurationSeconds));
        AppendCard(sb, "采样点数", stats.SampleCount.ToString("N0", culture));
        AppendCard(sb, "峰值功率", stats.PeakPowerWatts.ToString("F3", culture) + " W");
        AppendCard(sb, "能量", stats.EnergyWh.ToString("F3", culture) + " Wh");
        AppendCard(sb, "平均电压", stats.AverageVoltage.ToString("F3", culture) + " V");
        AppendCard(sb, "保护采样", stats.AlarmSamples.ToString("N0", culture));
        sb.AppendLine("</div>");

        sb.AppendLine("<div class=\"two\">");
        sb.AppendLine("<section><h2>会话信息</h2><dl class=\"kv\">");
        AppendDl(sb, "设备型号", session.DeviceName);
        AppendDl(sb, "型号 ID", session.ModelId);
        AppendDl(sb, "序列号", session.SerialNumber);
        AppendDl(sb, "固件", session.Firmware);
        AppendDl(sb, "电压范围", $"{stats.MinVoltage:F3} – {stats.MaxVoltage:F3} V");
        AppendDl(sb, "电流范围", $"{stats.MinCurrent:F4} – {stats.MaxCurrent:F4} A");
        AppendDl(sb, "平均功率", $"{stats.AveragePower:F3} W");
        AppendDl(sb, "备注", string.IsNullOrWhiteSpace(session.Notes) ? "—" : session.Notes);
        sb.AppendLine("</dl></section>");
        sb.AppendLine("<section><h2>输出曲线</h2>");
        AppendChart(sb, session.Samples);
        sb.AppendLine("<div class=\"legend\"><span><i class=\"dot\" style=\"background:var(--accent)\"></i>输出电压 (V)</span><span><i class=\"dot\" style=\"background:var(--amber)\"></i>输出电流 (A)</span></div></section>");
        sb.AppendLine("</div>");

        sb.AppendLine("<section><h2>事件时间线</h2><div class=\"scroll\"><table><thead><tr><th>时间</th><th>类型</th><th>事件</th></tr></thead><tbody>");
        if (session.Events.Count == 0)
            sb.AppendLine("<tr><td colspan=\"3\">没有事件记录。</td></tr>");
        foreach (var ev in session.Events)
        {
            sb.Append("<tr><td>").Append(E(ev.Timestamp.LocalDateTime.ToString("HH:mm:ss", culture))).Append("</td><td><span class=\"pill\">")
                .Append(E(ev.Kind)).Append("</span></td><td>").Append(E(ev.Message)).AppendLine("</td></tr>");
        }
        sb.AppendLine("</tbody></table></div></section>");

        sb.AppendLine("<section><h2>采样明细</h2><div class=\"scroll\"><table><thead><tr><th>#</th><th>时间</th><th>设定 V</th><th>设定 A</th><th>输出 V</th><th>输出 A</th><th>功率 W</th><th>输入 V</th><th>温度 °C</th><th>模式</th><th>保护</th><th>输出</th><th>Ah</th><th>Wh</th></tr></thead><tbody>");
        foreach (var s in session.Samples)
        {
            sb.Append("<tr>");
            sb.Append("<td>").Append(s.ReadNumber.ToString(culture)).Append("</td>");
            sb.Append("<td>").Append(E(s.Timestamp.LocalDateTime.ToString("HH:mm:ss", culture))).Append("</td>");
            sb.Append("<td>").Append(s.SetVoltage.ToString("F3", culture)).Append("</td>");
            sb.Append("<td>").Append(s.SetCurrent.ToString("F4", culture)).Append("</td>");
            sb.Append("<td>").Append(s.OutputVoltage.ToString("F3", culture)).Append("</td>");
            sb.Append("<td>").Append(s.OutputCurrent.ToString("F4", culture)).Append("</td>");
            sb.Append("<td>").Append(s.OutputPower.ToString("F3", culture)).Append("</td>");
            sb.Append("<td>").Append(s.InputVoltage.ToString("F2", culture)).Append("</td>");
            sb.Append("<td>").Append(s.SystemTemperatureC.ToString("F0", culture)).Append("</td>");
            sb.Append("<td>").Append(s.Regulation == RegulationMode.ConstantCurrent ? "CC" : s.Regulation == RegulationMode.ConstantVoltage ? "CV" : "—").Append("</td>");
            sb.Append("<td>").Append(E(s.Protection.ToString())).Append("</td>");
            sb.Append("<td>").Append(s.OutputEnabled ? "开" : "关").Append("</td>");
            sb.Append("<td>").Append(s.BatteryAh.ToString("F3", culture)).Append("</td>");
            sb.Append("<td>").Append(s.BatteryWh.ToString("F3", culture)).Append("</td>");
            sb.AppendLine("</tr>");
        }
        sb.AppendLine("</tbody></table></div></section>");
        sb.Append("<div class=\"foot\">由 DC Power Controller 自动生成 · ")
            .Append(E(DateTimeOffset.Now.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", culture)))
            .AppendLine(" · 本报告为本地分析结果，不替代硬件安全措施。</div>");
        sb.AppendLine("</div></body></html>");
        return sb.ToString();
    }

    private static void AppendMeta(StringBuilder sb, string label, string value)
        => sb.Append("<div><span>").Append(E(label)).Append("</span><b>").Append(E(value)).AppendLine("</b></div>");

    private static void AppendCard(StringBuilder sb, string label, string value)
        => sb.Append("<div class=\"card\"><span>").Append(E(label)).Append("</span><strong>").Append(E(value)).AppendLine("</strong></div>");

    private static void AppendDl(StringBuilder sb, string label, string value)
        => sb.Append("<dt>").Append(E(label)).Append("</dt><dd>").Append(E(string.IsNullOrWhiteSpace(value) ? "—" : value)).AppendLine("</dd>");

    private static void AppendChart(StringBuilder sb, IReadOnlyList<SampleRecord> samples)
    {
        sb.AppendLine("<svg class=\"chart\" viewBox=\"0 0 520 210\" role=\"img\" aria-label=\"电压和电流趋势\">");
        sb.AppendLine("<rect x=\"0\" y=\"0\" width=\"520\" height=\"210\" rx=\"10\" fill=\"#f8fafd\"/>");
        for (var i = 0; i <= 4; i++)
        {
            var y = 18 + i * 42;
            sb.Append("<line x1=\"36\" y1=\"").Append(y).Append("\" x2=\"490\" y2=\"").Append(y).Append("\" stroke=\"#e8eef6\" stroke-width=\"1\"/>");
        }
        if (samples.Count == 0)
        {
            sb.AppendLine("<text x=\"260\" y=\"110\" text-anchor=\"middle\" fill=\"#94a3b8\" font-size=\"13\">没有采样数据</text></svg>");
            return;
        }
        var shown = samples.Count > 600 ? samples.Skip(samples.Count - 600).ToArray() : samples.ToArray();
        var maxV = Math.Max(1, shown.Max(s => s.OutputVoltage) * 1.12);
        var maxI = Math.Max(0.1, shown.Max(s => s.OutputCurrent) * 1.12);
        var inv = CultureInfo.InvariantCulture;
        sb.Append("<polyline fill=\"none\" stroke=\"#2563eb\" stroke-width=\"2.2\" points=\"");
        for (var i = 0; i < shown.Length; i++)
        {
            var x = 36 + (shown.Length == 1 ? 0.5 : i / (double)(shown.Length - 1)) * 454;
            var y = 186 - Math.Clamp(shown[i].OutputVoltage / maxV, 0, 1.1) * 160;
            sb.Append(x.ToString("F1", inv)).Append(',').Append(y.ToString("F1", inv)).Append(' ');
        }
        sb.AppendLine("\"/>");
        sb.Append("<polyline fill=\"none\" stroke=\"#d97706\" stroke-width=\"2\" stroke-dasharray=\"5 4\" points=\"");
        for (var i = 0; i < shown.Length; i++)
        {
            var x = 36 + (shown.Length == 1 ? 0.5 : i / (double)(shown.Length - 1)) * 454;
            var y = 186 - Math.Clamp(shown[i].OutputCurrent / maxI, 0, 1.1) * 160;
            sb.Append(x.ToString("F1", inv)).Append(',').Append(y.ToString("F1", inv)).Append(' ');
        }
        sb.AppendLine("\"/>");
        sb.Append("<text x=\"40\" y=\"14\" fill=\"#2563eb\" font-size=\"11\">V max ")
            .Append(E(maxV.ToString("0.###", inv))).Append("</text>");
        sb.Append("<text x=\"486\" y=\"14\" fill=\"#d97706\" font-size=\"11\" text-anchor=\"end\">A max ")
            .Append(E(maxI.ToString("0.####", inv))).AppendLine("</text></svg>");
    }

    public static string FormatDuration(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours} 小时 {span.Minutes} 分 {span.Seconds} 秒";
        if (span.TotalMinutes >= 1) return $"{span.Minutes} 分 {span.Seconds} 秒";
        return $"{span.Seconds} 秒";
    }

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? "");
}
