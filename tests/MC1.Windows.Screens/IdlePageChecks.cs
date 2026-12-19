using System.Collections.Specialized;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

internal static class IdlePageChecks
{
    // After the workspace checks, both radios are offline and Home is visible.
    public static void Run(MainWindowViewModel main, Action<int> pump, Action<bool, string> check)
    {
        var core = AppHost.Core;
        var original = core.RadioId!;
        var contacts = main.Contacts.Contacts;
        var radios = main.Radio.KnownRadios;
        int contactChanges = 0, radioChanges = 0;
        void ContactsChanged(object? sender, NotifyCollectionChangedEventArgs e) => contactChanges++;
        void RadiosChanged(object? sender, NotifyCollectionChangedEventArgs e) => radioChanges++;
        contacts.CollectionChanged += ContactsChanged;
        radios.CollectionChanged += RadiosChanged;
        try
        {
            core.SetOfflineRadio("empty");
            for (var i = 0; i < 20; i++) core.Notify(DataKind.Radio);
            pump(500);
            check(contactChanges == 0 && radioChanges == 0, "Hidden Contacts and Radio lists skipped a burst of changes");

            main.Navigate(Page.Radio);
            check(radios.Any(r => r.IsCurrent && r.Radio.Id == "empty"), "Radio shows the newly selected offline profile");
            main.Navigate(Page.Contacts);
            check(contacts.Count == 0, "Contacts opens on the newly selected profile");
            core.SetOfflineRadio(original);
            pump(500);
            check(contacts.Any(r => r.Contact.Id == "relay"), "Visible Contacts still refreshes after a radio change");
        }
        finally
        {
            contacts.CollectionChanged -= ContactsChanged;
            radios.CollectionChanged -= RadiosChanged;
            if (core.RadioId != original) core.SetOfflineRadio(original);
            main.Navigate(Page.Home);
        }

        int runs = 0;
        Debouncer? refresh = null;
        refresh = new Debouncer(TimeSpan.FromMilliseconds(15), () =>
        {
            if (++runs == 1) refresh!.Trigger();
        });
        Debouncer.Hold();
        try
        {
            Parallel.For(0, 500, _ => refresh.Trigger());
            pump(100);
            check(runs == 0, "Startup holds a burst of worker refreshes");
        }
        finally { Debouncer.Release(); }
        pump(350);
        check(runs == 2, "Release coalesces the burst and preserves a change raised during refresh");
    }
}
