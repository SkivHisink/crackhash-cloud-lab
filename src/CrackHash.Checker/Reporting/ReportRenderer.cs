using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CrackHash.Checker.Reporting;

public static class ReportRenderer
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string ToJson(CheckReport report) => JsonSerializer.Serialize(report, Json);

    public static string ToText(CheckReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Проверка CrackHash, ЛР {report.Lab} — {report.Student}, попытка {report.AttemptId}");
        sb.AppendLine($"Вердикт: {Ru(report.Verdict)}");
        if (report.Submission.Commit is not null)
        {
            sb.AppendLine($"Сдача: {report.Submission.Repository} @ {report.Submission.Commit} ({report.Submission.Path})");
        }

        if (report.Error is not null)
        {
            sb.AppendLine($"Ошибка: {report.Error}");
        }

        sb.AppendLine();
        sb.AppendLine("Статические проверки манифестов:");
        foreach (var item in report.StaticChecks)
        {
            sb.AppendLine($"  [{Mark(item.Status)}] {item.Title}");
            foreach (var problem in item.Problems)
            {
                sb.AppendLine($"        - {problem}");
            }
        }

        if (report.Calibration is { } c)
        {
            sb.AppendLine();
            sb.AppendLine($"Калибровка: maxLength 4 — {c.Length4Seconds} с, maxLength 5 — {c.Length5Seconds} с → в сценариях отказов maxLength {c.LongLength}");
        }

        sb.AppendLine();
        sb.AppendLine("Сценарии:");
        foreach (var s in report.Scenarios)
        {
            sb.AppendLine($"  [{Mark(s.Status)}] {s.Title} ({s.DurationSeconds:F0} с){(s.Reason is null ? string.Empty : $" — {s.Reason}")}");
            foreach (var e in s.Evidence)
            {
                sb.AppendLine($"        • {e}");
            }
        }

        return sb.ToString();
    }

    public static string ToHtml(CheckReport report)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"ru\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.Append($"<title>Проверка CrackHash {E(report.AttemptId)}</title><style>");
        sb.Append("body{font:15px/1.5 system-ui,sans-serif;margin:0 auto;max-width:900px;padding:16px;color:#1d2433;background:#fff}");
        sb.Append("h1{font-size:22px}h2{font-size:17px;margin-top:28px}table{border-collapse:collapse;width:100%}td,th{border-bottom:1px solid #e3e6ee;padding:6px 8px;text-align:left;vertical-align:top}");
        sb.Append(".Pass{color:#1a7f37}.Fail{color:#c62828}.Warn{color:#9a6700}.InfraError{color:#6f42c1}.Skipped{color:#6b7280}code{font-size:13px}small{color:#6b7280}");
        sb.Append("@media (prefers-color-scheme:dark){body{background:#12151c;color:#e6e9ef}td,th{border-color:#2a2f3a}}</style></head><body>");
        sb.Append($"<h1>CrackHash, ЛР {report.Lab}: <span class=\"{report.Verdict}\">{Ru(report.Verdict)}</span></h1>");
        sb.Append($"<p>Студент <b>{E(report.Student)}</b> · попытка <code>{E(report.AttemptId)}</code> · {report.StartedAt:yyyy-MM-dd HH:mm} UTC · проверяльщик {E(report.CheckerVersion)}</p>");
        if (report.Submission.Commit is not null)
        {
            sb.Append($"<p>Сдача <code>{E(report.Submission.Repository)}</code> @ <code>{E(report.Submission.Commit)}</code>, путь <code>{E(report.Submission.Path)}</code></p>");
        }

        if (report.PolicyRelaxed)
        {
            sb.Append("<p class=\"Warn\">Политика образов ослаблена (отладочный запуск из рабочей копии).</p>");
        }

        if (report.Error is not null)
        {
            sb.Append($"<p class=\"Fail\">{E(report.Error)}</p>");
        }

        // Summary first: the verdict of every scenario on one screen, details below.
        sb.Append("<h2>Сводка</h2><table><tr><th>Сценарий</th><th>Результат</th><th>Время</th></tr>");
        foreach (var s in report.Scenarios)
        {
            sb.Append($"<tr><td>{E(s.Title)}</td><td class=\"{s.Status}\"><b>{Ru(s.Status)}</b></td><td><small>{s.DurationSeconds:F0} с</small></td></tr>");
        }

        var staticGroups = report.StaticChecks.GroupBy(c => c.Status).OrderBy(g => g.Key).Select(g => $"<span class=\"{g.Key}\">{Ru(g.Key)}: {g.Count()}</span>");
        sb.Append($"</table><p>Статические проверки манифестов: {string.Join(" · ", staticGroups)}</p>");

        sb.Append("<h2>Сценарии: доказательства</h2><table><tr><th>Результат</th><th>Сценарий</th><th>Доказательства</th></tr>");
        foreach (var s in report.Scenarios)
        {
            sb.Append($"<tr><td class=\"{s.Status}\">{Ru(s.Status)}</td><td>{E(s.Title)}<br><small>{s.DurationSeconds:F0} с</small>");
            if (s.Reason is not null)
            {
                sb.Append($"<br><span class=\"{s.Status}\">{E(s.Reason)}</span>");
            }

            sb.Append("</td><td>");
            sb.Append(string.Join("<br>", s.Evidence.Select(E)));
            sb.Append("</td></tr>");
        }

        sb.Append("</table><h2>Статические проверки</h2><table><tr><th>Результат</th><th>Проверка</th><th>Замечания</th></tr>");
        foreach (var c in report.StaticChecks)
        {
            sb.Append($"<tr><td class=\"{c.Status}\">{Ru(c.Status)}</td><td>{E(c.Title)}</td><td>{string.Join("<br>", c.Problems.Select(E))}</td></tr>");
        }

        sb.Append("</table><h2>Хронология</h2>");
        foreach (var s in report.Scenarios.Where(s => s.Timeline.Count > 0))
        {
            sb.Append($"<p><b>{E(s.Id)}</b></p><table>");
            foreach (var t in s.Timeline)
            {
                sb.Append($"<tr><td><small>{t.AtSeconds:F1} с</small></td><td>{E(t.Message)}</td></tr>");
            }

            sb.Append("</table>");
        }

        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static string Ru(CheckStatus status) => status switch
    {
        CheckStatus.Pass => "Пройден",
        CheckStatus.Fail => "Не пройден",
        CheckStatus.Warn => "Замечание",
        CheckStatus.InfraError => "Сбой стенда",
        _ => "Пропущен",
    };

    private static string Mark(CheckStatus status) => status switch
    {
        CheckStatus.Pass => "PASS",
        CheckStatus.Fail => "FAIL",
        CheckStatus.Warn => "WARN",
        CheckStatus.InfraError => "INFRA",
        _ => "SKIP",
    };
}
