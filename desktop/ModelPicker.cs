using System.Windows.Controls;

namespace Studio;

internal static class ModelPicker
{
    internal static void Update(ComboBox field, RouterModel[] options, string? initialValue = null)
    {
        var value = initialValue ?? field.Text;
        field.ItemsSource = options;
        field.SelectedItem = options.FirstOrDefault(model => model.Id == value);
        field.Text = value;
    }

    internal static Preferences.Models Selection(ComboBox chat, ComboBox build) =>
        new(chat.Text.Trim(), build.Text.Trim());
}
