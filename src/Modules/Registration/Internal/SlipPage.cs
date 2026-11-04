using System.Globalization;
using System.Net;

namespace TriageHub.Modules.Registration.Internal;

/// <summary>
/// The token slip: an 80 mm page for the receipt printer (LLD §3 TokenPrinter: HTML + <c>window.print()</c> with
/// <c>@page</c> 80 mm). It shows the token and the time only, never a name or any identifier, because the patient
/// carries it and the waiting-room display shows tokens (ADR 0015 B4). Malayalam is printed through the driver's fonts.
/// Phase 1 data is synthetic, so the slip carries the "Synthetic" tag like every screen (ADR 0019 §8).
/// </summary>
internal static class SlipPage
{
    public static string Render(string token, DateTimeOffset arrivedAt)
    {
        var time = arrivedAt.ToOffset(Identity.Ist).ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture);
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Token {{WebUtility.HtmlEncode(token)}}</title>
            <style>
            @page { size: 80mm 90mm; margin: 0; }
            html, body { margin: 0; padding: 0; background: #fff; color: #000; }
            body { box-sizing: border-box; width: 80mm; height: 90mm; padding: 5mm; overflow: hidden; font-family: "Noto Sans Malayalam", "Noto Sans", system-ui, sans-serif; text-align: center; }
            .brand { font-size: 4.2mm; font-weight: 700; letter-spacing: 0.3mm; }
            .synthetic { display: inline-block; margin-left: 1.5mm; padding: 0 1mm; border: 0.3mm solid #000; border-radius: 0.8mm; font-size: 3mm; font-weight: 600; letter-spacing: 0; vertical-align: 0.4mm; }
            .label { margin-top: 5mm; font-size: 4.2mm; }
            .token { margin: 2mm 0 4mm; font-size: 20mm; font-weight: 700; line-height: 1.1; word-break: break-all; }
            .time { font-size: 4.2mm; }
            .wait { margin-top: 5mm; padding-top: 3mm; border-top: 0.4mm solid #000; font-size: 4.2mm; line-height: 1.4; }
            </style>
            </head>
            <body>
            <div class="brand">TriageHub · Emergency<span class="synthetic">Synthetic</span></div>
            <div class="label">Your token</div>
            <div class="token">{{WebUtility.HtmlEncode(token)}}</div>
            <div class="time">{{time}}</div>
            <div class="wait">Please wait. The nurse will call your number.<br>ദയവായി കാത്തിരിക്കുക. നഴ്സ് നിങ്ങളുടെ നമ്പർ വിളിക്കും.</div>
            </body>
            </html>
            """;
    }
}
