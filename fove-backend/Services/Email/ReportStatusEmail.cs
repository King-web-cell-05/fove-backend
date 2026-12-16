using System.Text.Encodings.Web;
using fove_backend.Models;

namespace fove_backend.Services.Email;

public static class ReportStatusEmail
{
    /// <summary>Null for steps that only matter inside the team.</summary>
    public static EmailMessage? Create(
        string toAddress,
        string fullName,
        string reportTitle,
        HazardStatus status)
    {
        (string Subject, string Text)? news = status switch
        {
            HazardStatus.Verified => (
                "Your report was verified",
                "We checked your report and verified it. Other drivers now see it as a verified hazard. Thank you for making the road safer."),
            HazardStatus.InProgress => (
                "Repair has started",
                "The hazard you reported is being repaired. Please still take care when you pass."),
            HazardStatus.Resolved => (
                "The hazard you reported is resolved",
                "The hazard you reported is now marked as resolved. Thank you, your report made a difference."),
            HazardStatus.Rejected => (
                "We could not accept your report",
                "We looked at your report, but could not confirm it, so it is not shown on the map. You can send a new report with more details or photos if the hazard is there."),
            _ => null
        };

        if (news is not var (subject, text))
        {
            return null;
        }

        // Both are typed by the user
        var name = HtmlEncoder.Default.Encode(fullName);
        var title = HtmlEncoder.Default.Encode(reportTitle);

        return new EmailMessage(
            toAddress,
            subject,
            EmailLayout.Page(
                subject,
                EmailLayout.Text($"Hello {name},")
                + EmailLayout.Text(text)
                + EmailLayout.Note($"<strong>Your report:</strong> {title}")
                + EmailLayout.Note("Open your dashboard on FOVE Road Sense to see its full history.")),
            $"""
            Hello {fullName},

            {text}

            Your report: {reportTitle}

            Open your dashboard on FOVE Road Sense to see its full history.
            """);
    }
}
