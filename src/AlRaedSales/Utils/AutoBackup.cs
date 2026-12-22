using EntityDB.ServicesFolder;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.Utils;

/// <summary>
/// The scheduled backup of this machine: at sign-in, when the days set in the settings have passed since the last one,
/// a verified backup is taken in the background (the newest seven scheduled copies are kept). A failure is told and
/// tried again at the next sign-in. The smoke check never runs it (it would read this machine's settings).
/// </summary>
public static class AutoBackup
{
    public static readonly int[] Choices = [0, 1, 7];

    /// <summary>How many automatic copies may be kept.</summary>
    public static readonly int[] KeepChoices = [3, 7, 14, 30];

    public static async Task RunIfDue()
    {
        if (Headless.Active) return;
        var s = LocalSettings.Load();
        if (s.AutoBackupDays <= 0) return;
        if (s.LastAutoBackup is { } last && (DateTime.Now - last).TotalDays < s.AutoBackupDays) return;
        await RunNow();
    }

    /// <summary>Takes the automatic copy now, into this machine's chosen folder, and keeps the chosen number of copies.</summary>
    public static async Task<bool> RunNow()
    {
        var s = LocalSettings.Load();
        try
        {
            var r = await SD.Get<BackupService>().AutoBackup(s.AutoBackupKeep, s.AutoBackupFolder);
            if (r.IsOk)
            {
                LocalSettings.Update(x => x.LastAutoBackup = DateTime.Now);
                SD.Notify(string.Format(Lang.Msg_AutoBackupDone, r.Value), NotifyKind.Success);
                return true;
            }
            SD.Notify(Lang.Err_AutoBackupFailed, NotifyKind.Error);
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            SD.Notify(Lang.Err_AutoBackupFailed, NotifyKind.Error);
        }
        return false;
    }
}
