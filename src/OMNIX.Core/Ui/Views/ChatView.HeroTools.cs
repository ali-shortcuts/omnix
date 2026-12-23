using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OMNIX.Core.Logging;

namespace OMNIX.Core.Ui
{
    /// <summary>Empty-chat hero (Shortcut Kernel + Preview badge),
    /// categorized Tools panel, and the ☰ update-check hook.
    /// Split from ChatView.xaml.cs to keep that file navigable.</summary>
    public partial class ChatView
    {
        private DispatcherTimer _kernelTimer;
        private double _kernelAngle;

        /// <summary>Raised by the ☰ Check-for-updates item; the
        /// workspace header owns the update banner/button.</summary>
        public event EventHandler CheckUpdatesRequested;

        /// <summary>Hero visible only with zero turns in bubble view.
        /// The orbit animation is one light 60 ms timer, stopped as
        /// soon as a message exists or the pane unloads — Office
        /// never pays for it during real work.</summary>
        private void UpdateEmptyHero()
        {
            bool empty = _allTurns.Count == 0 && !TranscriptVisible;
            EmptyHero.Visibility = empty
                ? Visibility.Visible : Visibility.Collapsed;
            if (empty) StartKernelAnimation();
            else StopKernelAnimation();
        }

        private void StartKernelAnimation()
        {
            if (_kernelTimer != null) return;
            _kernelTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(60)
            };
            _kernelTimer.Tick += (sender, args) =>
            {
                _kernelAngle += 0.045;
                Canvas.SetLeft(KernelNode,
                    85 + 60 * Math.Cos(_kernelAngle) - 6.5);
                Canvas.SetTop(KernelNode,
                    85 + 60 * Math.Sin(_kernelAngle) - 6.5);
                double pulse = 24 + 3 * Math.Sin(_kernelAngle * 2);
                KernelCore.Width = pulse;
                KernelCore.Height = pulse;
                Canvas.SetLeft(KernelCore, 85 - pulse / 2);
                Canvas.SetTop(KernelCore, 85 - pulse / 2);
            };
            _kernelTimer.Start();
        }

        private void StopKernelAnimation()
        {
            if (_kernelTimer == null) return;
            _kernelTimer.Stop();
            _kernelTimer = null;
        }

        private void OnMenuTools(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_tools");
            ToolsBorder.Visibility = Visibility.Visible;
            RenderTools();
            ToolsSearch.Focus();
        }

        private void OnToolsClose(object sender, RoutedEventArgs e)
        {
            ToolsBorder.Visibility = Visibility.Collapsed;
        }

        private void OnToolsSearchChanged(object sender,
            TextChangedEventArgs e)
        {
            if (ToolsBorder.Visibility == Visibility.Visible)
                RenderTools();
        }

        private void OnMenuCheckUpdates(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_check_updates");
            var handler = CheckUpdatesRequested;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private string LocalCount(int count, string lang)
        {
            return Localization.BidiText.LocalizeDigits(
                count.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
                Localization.Strings.IsPersian(lang));
        }

        /// <summary>Categorized graphical tool cards from the real
        /// capability registry (all hosts), searchable fa/en. Card
        /// click drafts a use-this-tool prompt in the composer.
        /// Rendering is capped; search narrows the full catalog.</summary>
        private void RenderTools()
        {
            string lang = UiLanguage;
            var entries = new List<Tools.ToolCatalogEntry>();
            foreach (var host in new[]
            {
                Context.HostType.Excel, Context.HostType.Word,
                Context.HostType.PowerPoint
            })
            {
                foreach (var d in
                    Context.OfficeCapabilityRegistry.ForHost(host))
                {
                    entries.Add(new Tools.ToolCatalogEntry
                    {
                        Host = host.ToString(),
                        Id = d.Id,
                        Category = d.Category,
                        Description = d.Description,
                        DescriptionFa = d.DescriptionFa,
                        Arguments = d.Arguments
                    });
                }
            }
            var groups = Tools.ToolCatalog.Group(
                entries, ToolsSearch.Text, lang);
            int total = 0;
            foreach (var g in groups) total += g.Entries.Count;
            ToolsCount.Text = string.Format(
                Localization.Strings.T("S.Tools.Count", lang),
                LocalCount(total, lang));
            ToolsPanel.Children.Clear();
            if (total == 0)
            {
                var none = new TextBlock
                {
                    Text = Localization.Strings.T("S.Tools.None", lang),
                    FontSize = 12.5,
                    Margin = new Thickness(4, 8, 4, 8)
                };
                none.SetResourceReference(
                    TextBlock.ForegroundProperty, "B.ForegroundDim");
                ToolsPanel.Children.Add(none);
                return;
            }
            int rendered = 0;
            foreach (var group in groups)
            {
                var header = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(2, 10, 2, 4)
                };
                var icon = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(7, 2, 7, 2),
                    Margin = new Thickness(0, 0, 7, 0)
                };
                icon.SetResourceReference(
                    Border.BackgroundProperty, "B.Accent");
                var glyph = new TextBlock
                {
                    Text = group.IconGlyph,
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    FontFamily = new FontFamily(
                        "Segoe UI Symbol, Arial")
                };
                glyph.SetResourceReference(
                    TextBlock.ForegroundProperty, "B.AccentForeground");
                icon.Child = glyph;
                header.Children.Add(icon);
                var title = new TextBlock
                {
                    Text = group.Host + " · " + group.Title + "  (" +
                        LocalCount(group.Entries.Count, lang) + ")",
                    FontSize = 13,
                    FontWeight = FontWeights.Bold,
                    VerticalAlignment = VerticalAlignment.Center
                };
                title.SetResourceReference(
                    TextBlock.ForegroundProperty, "B.Foreground");
                header.Children.Add(title);
                ToolsPanel.Children.Add(header);
                foreach (var entry in group.Entries)
                {
                    if (rendered >= 140) break;
                    rendered++;
                    var card = new Border
                    {
                        CornerRadius = new CornerRadius(9),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(9, 6, 9, 6),
                        Margin = new Thickness(2, 3, 2, 3),
                        Cursor = System.Windows.Input.Cursors.Hand
                    };
                    card.SetResourceReference(
                        Border.BackgroundProperty, "B.Background");
                    card.SetResourceReference(
                        Border.BorderBrushProperty, "B.Border");
                    var stack = new StackPanel();
                    var idText = new TextBlock
                    {
                        Text = entry.Id,
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        FlowDirection = FlowDirection.LeftToRight,
                        TextAlignment = TextAlignment.Left
                    };
                    idText.SetResourceReference(
                        TextBlock.ForegroundProperty, "B.Foreground");
                    stack.Children.Add(idText);
                    var desc = new TextBlock
                    {
                        Text = entry.DisplayDescription(lang),
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 2, 0, 0)
                    };
                    desc.SetResourceReference(
                        TextBlock.ForegroundProperty, "B.ForegroundDim");
                    stack.Children.Add(desc);
                    card.Child = stack;
                    string capturedId = entry.Id;
                    card.MouseLeftButtonUp += (sender, args) =>
                    {
                        ToolsBorder.Visibility = Visibility.Collapsed;
                        InputBox.Text = string.Format(
                            Localization.Strings.T(
                                "S.Tools.UsePrompt", UiLanguage),
                            capturedId);
                        InputBox.CaretIndex = InputBox.Text.Length;
                        InputBox.Focus();
                    };
                    ToolsPanel.Children.Add(card);
                }
                if (rendered >= 140) break;
            }
        }
    }
}
