using System.IO;
using AlRaedSales.Controls;
using Domain;
using Domain.Security;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.Utils;

public enum NotifyKind { Info, Success, Error }

/// <summary>Process-wide UI state: the host, the signed-in user, the main window, preferences, notifications.</summary>
public static class SD
{
    public static IHost? Host { get; set; }
    public static MainWindow? Main { get; set; }
    public static UiPreferences Prefs { get; set; } = new();

    public static T Get<T>() where T : notnull => Host!.Services.GetRequiredService<T>();
    public static UserContext User => Get<UserContext>();

    public static void SavePrefs()
    {
        if (Headless.Active) return; // the smoke check never touches the user's preferences
        if (Prefs.Save() is { } error) ErrorLog.Write(error);
    }

    /// <summary>Shows a toast in the main window; before it exists, the system dialog.</summary>
    public static void Notify(string message, NotifyKind kind = NotifyKind.Info)
    {
        if (kind == NotifyKind.Error) Headless.Report?.Invoke("toast", message);
        Headless.Notice?.Invoke(message);
        if (Main is { IsLoaded: true }) Main.ShowToast(message, kind);
        else DialogWindow.Alert(message, kind == NotifyKind.Error ? DialogKind.Danger : DialogKind.Info);
    }

    /// <summary>Reports a service result: success text on Ok, the mapped failure text otherwise.</summary>
    public static bool Report(Result r, string? successText = null)
    {
        if (r.IsOk)
        {
            if (successText is not null) Notify(successText, NotifyKind.Success);
            return true;
        }
        Notify(UiText.For(r), NotifyKind.Error);
        return false;
    }

    /// <summary>Delete-style confirmation: Enter does not confirm, focus starts on Cancel.</summary>
    public static bool Confirm(string question) => DialogWindow.ConfirmDanger(question);
}

public static class UiText
{
    /// <summary>Maps a result to user text: its detail key from Lang.resx (with '|'-separated args), else its code.</summary>
    public static string For(Result r)
    {
        var text = r.Detail is null ? null : Lang.ResourceManager.GetString(r.Detail, Lang.Culture);
        text ??= Lang.ResourceManager.GetString("Res_" + r.Code, Lang.Culture) ?? r.Code.ToString();
        if (r.Arg is null) return text;
        return string.Format(text, r.Arg.Split('|').Cast<object>().ToArray());
    }
}

public static class ErrorLog
{
    public static void Write(Exception ex)
    {
        if (Headless.Active) { Headless.Report!("errorlog", ex.ToString()); return; }
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlRaedSales");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "errors.log"), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n\n");
        }
        catch (IOException) { }
    }
}
