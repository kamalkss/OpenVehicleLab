using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using static OpenVehicleLab.Core.Export.HtmlReportWriter;

namespace OpenVehicleLab.Core.Export;

/// <summary>The check-up of the app as the first part of the report, with the same words.</summary>
internal static class HtmlCheckUpBlock
{
    public const string Style = """
        .topic{margin:22px 0 4px;font-size:17px}
        h4{margin:0 0 2px;font-size:15px}
        .attention{border-left:5px solid #b3261e}
        .unchecked{border-left:5px dashed #7a8a90}
        .finding ul{margin:2px 0 6px;padding-left:20px}
        """;

    public static void Write(CheckUpPage page, TextWriter output)
    {
        output.WriteLine("<h2>Check-up</h2>");
        foreach (CheckUpSection section in page.Sections)
        {
            output.WriteLine($"<h3 class=\"topic\">{Text(section.Title)}</h3>");
            if (section.Summary.Length > 0)
            {
                output.WriteLine($"<p>{Text(section.Summary)}</p>");
            }

            foreach (CheckUpItem item in section.Items.Take(MaxRows))
            {
                WriteItem(section, item, output);
            }

            WriteLeftOut(section.Items.Length, output);
            if (section.Topic == CheckUpTopic.Faults && section.Items.Length > 0)
            {
                output.WriteLine("<p class=\"muted\">A code does not prove that a part is broken. Do not replace a part because of a code alone.</p>");
            }
        }
    }

    private static void WriteItem(CheckUpSection section, CheckUpItem item, TextWriter output)
    {
        string kind = item.Tone switch
        {
            CheckUpTone.Attention => " attention",
            CheckUpTone.NotChecked => " unchecked",
            _ => string.Empty,
        };
        output.WriteLine($"<div class=\"finding{kind}\"><h4>{Text(item.Title)}</h4>");
        string facts = string.Join(" · ", new[] { item.State, item.Module }.OfType<string>());
        if (facts.Length > 0)
        {
            output.WriteLine($"<p class=\"muted\">{Text(facts)}</p>");
        }

        output.WriteLine($"<p>{Text(item.Text)}</p>");
        if (item.Rows.Length > 0)
        {
            WriteRows(section, item.Rows, output);
        }

        if (item.Warning is not null)
        {
            output.WriteLine($"<p class=\"note\">{Text(item.Warning)}</p>");
        }

        WriteList("It could also be", item.OtherExplanations, output);
        WriteList("What to look at next", item.LookAtNext, output);
        output.WriteLine("</div>");
    }

    private static void WriteRows(CheckUpSection section, ImmutableArray<CheckUpRow> rows, TextWriter output)
    {
        output.WriteLine("<table>");
        if (section.ValueHeading is not null)
        {
            output.WriteLine($"<thead><tr><th></th><th>{Text(section.ValueHeading)}</th><th>{Text(section.ComparedHeading)}</th></tr></thead>");
        }

        output.WriteLine("<tbody>");
        foreach (CheckUpRow row in rows.Take(MaxRows))
        {
            string compared = section.ComparedHeading is null ? string.Empty : $"<td>{Text(row.Compared)}</td>";
            output.WriteLine($"<tr><td>{Text(row.Name)}</td><td>{Text(row.Value)}</td>{compared}</tr>");
        }

        output.WriteLine("</tbody></table>");
        WriteLeftOut(rows.Length, output);
    }
}
