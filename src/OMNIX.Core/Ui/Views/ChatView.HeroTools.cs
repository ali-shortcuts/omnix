using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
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
        private DispatcherTimer _toolsSearchTimer;
        private bool _heroHooksWired;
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
            if (!_heroHooksWired)
            {
                _heroHooksWired = true;
                // Reparent/reload and tab switches: hero + animation
                // must re-sync instead of staying stale/static.
                Loaded += (sender, args) => UpdateEmptyHero();
                IsVisibleChanged += (sender, args) => UpdateEmptyHero();
                ToolsBorder.PreviewKeyDown += OnToolsPreviewKeyDown;
            }
            // Every empty new chat carries the Preview badge (Ali),
            // including the plain-transcript view: gating on
            // the old transcript gate hid the badge there.
            bool empty = _allTurns.Count == 0 && IsVisible;
            EmptyHero.Visibility = empty
                ? Visibility.Visible : Visibility.Collapsed;
            if (empty) StartKernelAnimation();
            else StopKernelAnimation();
        }

        /// <summary>Windows "Show animations" (ClientAreaAnimation):
        /// off means reduced motion — the kernel stays a still mark
        /// and scroll glides become instant jumps. Checked live, so
        /// toggling the OS setting needs no pane restart.</summary>
        internal static bool MotionAllowed()
        {
            try { return SystemParameters.ClientAreaAnimation; }
            catch { return true; }
        }

        private void StartKernelAnimation()
        {
            if (!MotionAllowed()) { StopKernelAnimation(); return; }
            if (_kernelTimer != null) return;
            // Reduced motion: Windows "animation effects" off means
            // the hero stays still (badge/text still show).
            try
            {
                if (!SystemParameters.ClientAreaAnimation) return;
            }
            catch { }
            _kernelTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(60)
            };
            _kernelTimer.Tick += (sender, args) =>
            {
                if (!MotionAllowed()) { StopKernelAnimation(); return; }
                if (!IsVisible ||
                    EmptyHero.Visibility != Visibility.Visible)
                    return;
                _kernelAngle = (_kernelAngle + 0.045) %
                    (2 * Math.PI);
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

        private IInputElement _toolsReturnFocus;

        private void OnMenuTools(object sender, RoutedEventArgs e)
        {
            RuntimeDiagnosticJournal.Ui("on_tools");
            _toolsReturnFocus = Keyboard.FocusedElement;
            ToolsBorder.Visibility = Visibility.Visible;
            RenderTools();
            ToolsScroll.ScrollToTop();
            ToolsSearch.Focus();
            ToolsSearch.SelectAll();
        }

        private void CloseTools(bool returnFocus)
        {
            ToolsBorder.Visibility = Visibility.Collapsed;
            if (_toolsSearchTimer != null) _toolsSearchTimer.Stop();
            if (returnFocus && _toolsReturnFocus != null)
                _toolsReturnFocus.Focus();
            else if (returnFocus)
                InputBox.Focus();
            _toolsReturnFocus = null;
        }

        private void OnToolsClose(object sender, RoutedEventArgs e)
        {
            CloseTools(returnFocus: true);
        }

        /// <summary>Esc closes Tools from anywhere inside it (search
        /// box, cards, close button) and returns focus to where the
        /// user was. Wired once from UpdateEmptyHero's hook setup.</summary>
        private void OnToolsPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape ||
                ToolsBorder.Visibility != Visibility.Visible) return;
            e.Handled = true;
            CloseTools(returnFocus: true);
        }

        private void OnToolsSearchChanged(object sender,
            TextChangedEventArgs e)
        {
            if (ToolsBorder.Visibility != Visibility.Visible) return;
            // Debounce: rebuilding up to 140 cards per keystroke on
            // the UI thread janks typing in a narrow pane.
            if (_toolsSearchTimer == null)
            {
                _toolsSearchTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(180)
                };
                _toolsSearchTimer.Tick += (s2, a2) =>
                {
                    _toolsSearchTimer.Stop();
                    if (ToolsBorder.Visibility == Visibility.Visible)
                    {
                        RenderTools();
                        // New result set starts at the top; keeping
                        // the old offset hid the first matches.
                        ToolsScroll.ScrollToTop();
                    }
                };
            }
            _toolsSearchTimer.Stop();
            _toolsSearchTimer.Start();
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
                    // Physical margins do not flip with FlowDirection:
                    // the gap belongs on the trailing side.
                    Margin = Localization.Strings.IsPersian(lang)
                        ? new Thickness(7, 0, 0, 0)
                        : new Thickness(0, 0, 7, 0)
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
                    Text = Tools.ToolCatalog.LocalizedHost(
                            group.Host, lang) + " · " +
                        Tools.ToolCatalog.LocalizedCategory(
                            group.Title, lang) + "  (" +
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
                    // Real Button: keyboard Tab/Enter/Space + screen
                    // reader role/name. A mouse-only Border card was
                    // unreachable without a pointer.
                    var card = new Button
                    {
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(9, 6, 9, 6),
                        Margin = new Thickness(2, 3, 2, 3),
                        Cursor = Cursors.Hand,
                        Focusable = true,
                        IsTabStop = true,
                        HorizontalContentAlignment =
                            HorizontalAlignment.Stretch,
                        VerticalContentAlignment =
                            VerticalAlignment.Center
                    };
                    card.Style = FindResource("ToolCardStyle") as Style;
                    card.SetResourceReference(
                        Control.BackgroundProperty, "B.Background");
                    card.SetResourceReference(
                        Control.BorderBrushProperty, "B.Border");
                    card.SetResourceReference(
                        Control.ForegroundProperty, "B.Foreground");
                    AutomationProperties.SetName(card,
                        entry.Id + ". " + entry.DisplayDescription(lang));
                    AutomationProperties.SetAutomationId(card,
                        "OMNIX.ToolCard." + entry.Id);
                    AutomationProperties.SetHelpText(card,
                        string.Format(Localization.Strings.T(
                            "S.Tools.UsePrompt", lang), entry.Id).Trim());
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
                    if (!string.IsNullOrWhiteSpace(entry.Arguments))
                    {
                        var argsText = new TextBlock
                        {
                            Text = entry.Arguments,
                            FontSize = 10.5,
                            FlowDirection = FlowDirection.LeftToRight,
                            TextAlignment = TextAlignment.Left,
                            TextWrapping = TextWrapping.Wrap,
                            Margin = new Thickness(0, 2, 0, 0)
                        };
                        argsText.SetResourceReference(
                            TextBlock.ForegroundProperty,
                            "B.ForegroundDim");
                        stack.Children.Add(argsText);
                    }
                    card.Content = stack;
                    string capturedId = entry.Id;
                    Action activate = () =>
                    {
                        CloseTools(false);
                        string prompt = string.Format(
                            Localization.Strings.T(
                                "S.Tools.UsePrompt", UiLanguage),
                            capturedId);
                        // Never destroy a draft the user already typed.
                        string draft = InputBox.Text;
                        InputBox.Text = string.IsNullOrWhiteSpace(draft)
                            ? prompt
                            : prompt + draft;
                        InputBox.CaretIndex = InputBox.Text.Length;
                        InputBox.Focus();
                    };
                    card.Click += (sender, args) => activate();
                    ToolsPanel.Children.Add(card);
                }
                if (rendered >= 140) break;
            }
            if (rendered < total)
                ToolsCount.Text += " · " + string.Format(
                    Localization.Strings.T("S.Tools.Showing", lang),
                    LocalCount(rendered, lang));
        }
    }
}
