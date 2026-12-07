using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using AIWorkbenchForVisualStudio.Core;
using AIWorkbenchForVisualStudio.Ui;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json.Linq;

namespace AIWorkbenchForVisualStudio;

public partial class WorkbenchToolWindowControl
{
    private readonly ClientPreferences preferences;
    private readonly Action<ClientPreferences>? savePreferences;
    private bool restoringPreferences = true;
    private bool fastSupported;
    private InteractionMode Interaction => (InteractionMode)Math.Max(0, ModeBox.SelectedIndex);

    private static ClientPreferences ReadPreferences()
    {
        if (WorkbenchPackage.Instance == null) return new ClientPreferences();
        ThreadHelper.ThrowIfNotOnUIThread();
        var options = WorkbenchPackage.Instance.Options;
        UiText.Select(options.InterfaceLanguage);
        return ClientPreferences.Parse(options.ChatPreferences);
    }

    private static void StorePreferences(ClientPreferences value)
    {
        if (WorkbenchPackage.Instance == null) return;
        ThreadHelper.ThrowIfNotOnUIThread();
        var options = WorkbenchPackage.Instance?.Options;
        if (options == null) return;
        options.ChatPreferences = value.Serialize();
        options.SaveSettingsToStorage();
    }

    private void InitializePreferences()
    {
        ModeBox.SelectedIndex = (int)preferences.Mode;
        PermissionBox.SelectedIndex = (int)preferences.Permissions;
        FastBox.IsChecked = preferences.Fast;
        ThinkBox.IsChecked = preferences.Think;
        OpsBox.IsChecked = preferences.Ops;
        ArchivedBox.IsChecked = preferences.ShowArchived;
        CollectionViewSource.GetDefaultView(entries).Filter = value => value is ChatEntry entry && (!entry.IsReasoning || preferences.Think);
        EffortBox.SelectionChanged += Preference_Changed;
        ModeBox.SelectionChanged += Preference_Changed;
        FastBox.Checked += Preference_Changed; FastBox.Unchecked += Preference_Changed;
        ThinkBox.Checked += Preference_Changed; ThinkBox.Unchecked += Preference_Changed;
        OpsBox.Checked += Preference_Changed; OpsBox.Unchecked += Preference_Changed;
        ArchivedBox.Checked += Preference_Changed; ArchivedBox.Unchecked += Preference_Changed;
        restoringPreferences = false;
    }

    private void SavePreferences()
    {
        if (restoringPreferences || disposed) return;
        try { savePreferences?.Invoke(preferences); }
        catch (Exception ex) { StatusLabel.Text = UiText.Get("PreferencesNotSaved") + ex.Message; }
    }

    private void Preference_Changed(object sender, RoutedEventArgs e)
    {
        if (restoringPreferences) return;
        if (sender == ModeBox) preferences.Mode = Interaction;
        else if (sender == EffortBox) preferences.Effort = Effort ?? "";
        else if (sender == FastBox) preferences.Fast = FastBox.IsChecked == true;
        else if (sender == ArchivedBox) preferences.ShowArchived = ArchivedBox.IsChecked == true;
        else if (sender == OpsBox)
        {
            preferences.Ops = OpsBox.IsChecked == true;
            foreach (var entry in entries.Where(entry => entry.IsCommand)) entry.IsExpanded = preferences.Ops;
        }
        else if (sender == ThinkBox)
        {
            preferences.Think = ThinkBox.IsChecked == true;
            CollectionViewSource.GetDefaultView(entries).Refresh();
        }
        SavePreferences();
    }

    private void SetModels(List<Choice> choices)
    {
        // Catalog refreshes must not erase a saved model just because it is temporarily absent.
        restoringPreferences = true;
        try
        {
            ModelBox.ItemsSource = choices;
            ModelBox.SelectedItem = choices.FirstOrDefault(x => x.Id == preferences.Model)
                ?? choices.FirstOrDefault(x => (bool?)x.Data["isDefault"] == true) ?? choices.FirstOrDefault();
            if (ModelBox.SelectedItem == null) { EffortBox.ItemsSource = null; fastSupported = false; FastBox.IsEnabled = false; }
        }
        finally { restoringPreferences = false; }
        if (preferences.Model.Length == 0 && ModelBox.SelectedItem is Choice selected)
        {
            preferences.Model = selected.Id; preferences.Effort = Effort ?? "";
            SavePreferences();
        }
    }

    private void Model_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (EffortBox == null || FastBox == null || ModelBox.SelectedItem is not Choice selected) return;
        var restore = restoringPreferences;
        restoringPreferences = true;
        try
        {
            var efforts = ((JArray?)selected.Data["supportedReasoningEfforts"] ?? new JArray())
                .Select(x => (string?)x["reasoningEffort"]).Where(x => x != null).ToList();
            EffortBox.ItemsSource = efforts;
            var defaultEffort = (string?)selected.Data["defaultReasoningEffort"];
            EffortBox.SelectedItem = efforts.Contains(preferences.Effort) ? preferences.Effort
                : efforts.Contains(defaultEffort) ? defaultEffort : efforts.FirstOrDefault();
            fastSupported = ((JArray?)selected.Data["additionalSpeedTiers"])?.Any(x => (string?)x == "fast") == true ||
                ((JArray?)selected.Data["serviceTiers"])?.Any(x => (string?)x["id"] == "fast") == true;
            FastBox.IsChecked = preferences.Fast;
            FastBox.IsEnabled = fastSupported && !actionBusy && !tracker.Busy;
            FastBox.ToolTip = fastSupported ? UiText.Get("UseFastProcessing") : UiText.Get("FastUnavailableForThisModelYourPreferenceIs");
        }
        finally { restoringPreferences = restore; }
        if (!restore)
        {
            preferences.Model = selected.Id;
            preferences.Effort = Effort ?? "";
            SavePreferences();
        }
    }
}
