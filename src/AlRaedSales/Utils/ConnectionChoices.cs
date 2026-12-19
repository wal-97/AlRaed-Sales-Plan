using System.Windows.Controls;
using Utility;
using Utility.Properties.Langs;

namespace AlRaedSales.Utils;

/// <summary>The connection-mode choice shared by the startup screen and the settings page.</summary>
public static class ConnectionChoices
{
    public static Choice<DbConnectionMode>[] Modes() =>
    [
        new(DbConnectionMode.SqlServer, Lang.ConnMode_SqlServer),
        new(DbConnectionMode.LocalDb, Lang.ConnMode_LocalDb),
    ];

    /// <summary>
    /// In LocalDB mode the server field shows the fixed LocalDB instance, read-only; in SQL Server mode it shows
    /// <paramref name="sqlServer"/> (the saved name, or what was typed before switching) and can be edited.
    /// </summary>
    public static void ShowMode(ComboBox mode, TextBox server, TextBlock hint, string sqlServer)
    {
        var local = mode.SelectedValue is DbConnectionMode.LocalDb;
        if (local)
        {
            if (!server.IsReadOnly) server.Tag = server.Text;
            server.Text = LocalSettings.LocalDbServer;
        }
        else if (server.IsReadOnly)
            server.Text = server.Tag as string ?? sqlServer;
        server.IsReadOnly = local;
        server.IsEnabled = !local;
        hint.Text = local ? Lang.Hint_LocalDb : Lang.Hint_NetworkServer;
    }
}
