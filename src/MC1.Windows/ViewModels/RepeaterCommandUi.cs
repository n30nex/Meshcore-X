using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

/// <summary>Shared behaviour for manual commands in the full and embedded consoles.</summary>
internal static class RepeaterCommandUi
{
    internal static string Label(ContactRecord node) => $"{node.DisplayName} · {node.PublicKeyHex[..8]}";
    internal static string ModeLabel => AppHost.Core.Settings.Current.ConfirmRepeaterCommands
        ? L.T("Confirm sends") : L.T("Sends immediately");

    // Commands are never changed here. In particular, keep spacing inside user-supplied values.
    internal static async Task<bool> CheckAdvert(string command, Func<Task<string>> version)
    {
        if (!command.Trim().Equals("advert.zerohop", StringComparison.OrdinalIgnoreCase)) return true;
        return RemoteAdminWorkspace.SupportsLocalAdvert(await version());
    }

    internal static async Task<bool> Prepare(string command, string destination, bool confirm,
        Func<bool> current, Func<string, Task<bool>> ask, Func<Task<string>> version, Action<string> report)
    {
        bool StillCurrent()
        {
            if (current()) return true;
            report(L.T("Repeater or connection changed. Command cancelled."));
            return false;
        }
        if (command.Length == 0 || command.Any(char.IsControl))
        {
            report(L.T("Enter one command at a time."));
            return false;
        }
        if (command.StartsWith("advert.zerohop", StringComparison.OrdinalIgnoreCase) &&
            command.Length != "advert.zerohop".Length)
        {
            report(L.T("Use advert.zerohop without arguments."));
            return false;
        }
        if (!StillCurrent()) return false;
        if (confirm)
        {
            var description = destination + "\n\n" + CommandHistory.Transcript(command, command);
            var lower = command.ToLowerInvariant();
            if (lower is "reboot" or "erase" or "reset" or "poweroff" or "clkreboot" ||
                lower.StartsWith("set radio") || lower.StartsWith("set freq"))
                description += "\n\n" + L.T("This command can take the repeater off the air.");
            if (!await ask(description)) return false;
            if (!StillCurrent()) return false;
        }
        if (!await CheckAdvert(command, version))
        {
            report(L.T("Advert skipped. Couldn’t verify MeshCore 1.14 or later."));
            return false;
        }
        return StillCurrent();
    }

    internal static async Task Run(ContactRecord node, string command, Func<bool> selected,
        Action record, Action<string, CliLineKind> output)
    {
        var core = AppHost.Core;
        var session = core.Session;
        var label = Label(node);
        bool Admin() => core.Db.GetRemoteSessionByKey(node.RadioId, node.PublicKey) is { IsConnected: true, IsAdmin: true };
        bool Current() => selected() && Admin() && core.IsConnected && core.Session == session && core.RadioId == node.RadioId &&
            core.Db.GetContactByKey(node.RadioId, node.PublicKey) is { ContactType: ContactType.Repeater, IsBlocked: false };
        void Write(string text, CliLineKind kind) => output($"[{label}] {text}", kind);
        try
        {
            if (!Admin())
            {
                Write(L.T("Sign in as admin first."), CliLineKind.Error);
                return;
            }
            if (!await Prepare(command, label, core.Settings.Current.ConfirmRepeaterCommands, Current,
                body => AppHost.Dialogs.Confirm(L.T("Send repeater command?"), body, L.T("Send"), true),
                () => core.Remote.SendCliAsync(node, "ver", requireAdmin: true), message => Write(message, CliLineKind.Error))) return;
            record();
            var reply = await core.Remote.SendCliAsync(node, command, TimeSpan.FromSeconds(12), requireAdmin: true);
            Write(reply.Length == 0 ? L.T("(empty reply)") : CommandHistory.Transcript(command, reply), CliLineKind.Output);
        }
        catch (Exception ex)
        {
            Write(CommandHistory.Transcript(command, ex.Message), CliLineKind.Error);
        }
    }

    internal static string[]? Toggle(IReadOnlyList<string> saved, string input)
    {
        var command = input.Trim().ToLowerInvariant();
        if (!RepeaterCommands.IsQuery(command)) return null;
        var next = saved.Where(c => !c.Equals(command, StringComparison.OrdinalIgnoreCase)).ToList();
        if (saved.Count == next.Count)
        {
            if (next.Count >= 12) return null;
            next.Insert(0, command);
        }
        return next.ToArray();
    }
}
