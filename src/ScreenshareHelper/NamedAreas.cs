using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;
using ScreenshareHelper.Properties;

namespace ScreenshareHelper
{
    /// <summary>
    /// Areas saved under a name, e.g. "PowerPoint". Like the areas in <see cref="AreaProfiles"/> they are absolute
    /// desktop coordinates, so each monitor layout has its own ones. All modes share them.
    /// </summary>
    internal static class NamedAreas
    {
        private sealed class Entry
        {
            public string Layout { get; set; }
            public string Name { get; set; }
            public string Area { get; set; }
        }

        /// <summary>The areas of the current monitor layout, sorted by name.</summary>
        public static List<(string name, Rectangle area)> Current()
        {
            var result = new List<(string name, Rectangle area)>();
            foreach (var entry in Load().Where(IsCurrentLayout).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
                if (AreaProfiles.TryParse(entry.Area, out var area))
                    result.Add((entry.Name, area));
            return result;
        }

        public static bool Exists(string name) => Load().Any(e => IsCurrentLayout(e) && SameName(e.Name, name));

        /// <summary>Saves an area, replacing one with the same name.</summary>
        public static void Save(string name, Rectangle area)
        {
            var entries = Load();
            entries.RemoveAll(e => IsCurrentLayout(e) && SameName(e.Name, name));
            entries.Add(new Entry { Layout = Settings.Default.AreaLayout, Name = name, Area = AreaProfiles.Format(area.Location, area.Size) });
            Store(entries);
        }

        /// <summary>Renames an area, replacing one that already has the new name.</summary>
        public static void Rename(string name, string newName)
        {
            var entries = Load();
            var renamed = entries.FirstOrDefault(e => IsCurrentLayout(e) && SameName(e.Name, name));
            if (renamed == null)
                return;
            entries.RemoveAll(e => e != renamed && IsCurrentLayout(e) && SameName(e.Name, newName));
            renamed.Name = newName;
            Store(entries);
        }

        public static void Delete(string name)
        {
            var entries = Load();
            entries.RemoveAll(e => IsCurrentLayout(e) && SameName(e.Name, name));
            Store(entries);
        }

        private static bool IsCurrentLayout(Entry entry) => entry.Layout == Settings.Default.AreaLayout;

        private static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.CurrentCultureIgnoreCase);

        private static List<Entry> Load()
        {
            try
            {
                if (!string.IsNullOrEmpty(Settings.Default.NamedAreas))
                    return JsonSerializer.Deserialize<List<Entry>>(Settings.Default.NamedAreas) ?? new List<Entry>();
            }
            catch (JsonException ex)
            {
                Debug.WriteLine(ex);
            }
            return new List<Entry>();
        }

        private static void Store(List<Entry> entries)
        {
            Settings.Default.NamedAreas = JsonSerializer.Serialize(entries);
            Settings.Default.Save();
        }

        /// <summary>Asks for the name of an area; null if cancelled. Asks before an existing one is replaced.</summary>
        public static string AskForName(string title, string name = "")
        {
            using var form = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                AutoScaleMode = AutoScaleMode.Font,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimizeBox = false,
                MaximizeBox = false,
                TopMost = true,
                Padding = new Padding(12),
            };
            var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
            var text = new TextBox { Text = name, Width = 280, MaxLength = 50 };
            var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right };
            var ok = new Button { Text = "OK", AutoSize = true, DialogResult = DialogResult.OK, Enabled = name.Trim() != "" };
            var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
            text.TextChanged += (s, e) => ok.Enabled = text.Text.Trim() != "";
            buttons.Controls.AddRange(new Control[] { ok, cancel });
            layout.Controls.AddRange(new Control[] { new Label { Text = "Name, e.g. PowerPoint:", AutoSize = true }, text, buttons });
            form.Controls.Add(layout);
            form.AcceptButton = ok;
            form.CancelButton = cancel;

            while (form.ShowDialog() == DialogResult.OK)
            {
                var newName = text.Text.Trim();
                if (SameName(newName, name) || !Exists(newName) || MessageBox.Show($"Replace the area \"{newName}\"?", "ScreenshareHelper",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    return newName;
            }
            return null;
        }
    }
}
