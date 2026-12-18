namespace AlRaedSales.Utils;

/// <summary>
/// The screen smoke check's switch (src/AlRaedSales.UiSmoke). Null in the program, so nothing changes there.
/// When set: dialogs are reported instead of shown, error toasts and error-log writes are reported, and the
/// user's preferences and error log are never written.
/// </summary>
internal static class Headless
{
    /// <summary>(kind, message): kind is "dialog", "toast" or "errorlog".</summary>
    internal static Action<string, string>? Report;

    internal static bool Active => Report is not null;

    /// <summary>Where save dialogs write and printouts land in the smoke check (no dialog, no browser).</summary>
    internal static string? FileDir;

    /// <summary>
    /// The answer to the next dialog when the smoke check expects one (a delete confirmation, an import summary):
    /// that dialog is answered and not reported. Used once, then cleared.
    /// </summary>
    internal static bool? AnswerNextDialog;

    /// <summary>The text typed into the next prompt (a reversal reason) when the smoke check expects one; used once.</summary>
    internal static string? AnswerNextPrompt;

    /// <summary>The last dialog answered that way, "title: message".</summary>
    internal static string? AnsweredDialog;

    /// <summary>Every notice shown (any kind), so the smoke check can see a warning that is not an error.</summary>
    internal static Action<string>? Notice;

    /// <summary>The file an open dialog returns in the smoke check.</summary>
    internal static string? OpenFile;
}
