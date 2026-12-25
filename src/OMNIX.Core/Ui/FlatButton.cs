using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Flat themed template for code-built buttons (chat-bubble copy /
    /// citation / journal buttons, dialog buttons, verified-model rows).
    /// Without it they fell back to the default WPF button chrome:
    /// light system hover/pressed fills with light themed text on them
    /// in Dark mode, and a dotted black focus rectangle invisible on
    /// dark/purple surfaces. Mirrors the XAML MiniButton/SetButton
    /// templates: hover/pressed fade, keyboard focus is the dual ring
    /// (outer Foreground border + inner AccentForeground ring — neither
    /// colour alone reaches 3:1 on both Surface and Accent/BubbleUser
    /// fills in both themes), disabled fades.
    /// </summary>
    internal static class FlatButton
    {
        private static ControlTemplate _template;
        private static Style _focusVisualStyle;

        public static void Apply(Button button)
        {
            if (button == null) return;
            if (_template == null) _template = BuildTemplate();
            button.Template = _template;
            button.FocusVisualStyle = null; // template trigger draws focus
            if (button.MinHeight < 24) button.MinHeight = 24; // WCAG target size
        }

        /// <summary>Accent focus rectangle for controls that keep their
        /// default template (dialog CheckBox): the default dotted black
        /// focus visual is invisible on the dark dialog background.</summary>
        public static Style FocusVisualStyle
        {
            get
            {
                if (_focusVisualStyle == null)
                {
                    var border = new FrameworkElementFactory(typeof(Border));
                    border.SetValue(Border.BorderThicknessProperty, new Thickness(2));
                    border.SetValue(Border.MarginProperty, new Thickness(-2));
                    border.SetResourceReference(Border.BorderBrushProperty, "B.Accent");
                    var template = new ControlTemplate { VisualTree = border };
                    _focusVisualStyle = new Style();
                    _focusVisualStyle.Setters.Add(new Setter(
                        Control.TemplateProperty, template));
                }
                return _focusVisualStyle;
            }
        }

        private static ControlTemplate BuildTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border), "bd");
            border.SetBinding(Border.BackgroundProperty,
                new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty,
                new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty,
                new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetBinding(Border.PaddingProperty,
                new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetBinding(ContentPresenter.HorizontalAlignmentProperty,
                new Binding("HorizontalContentAlignment") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetBinding(ContentPresenter.VerticalAlignmentProperty,
                new Binding("VerticalContentAlignment") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetValue(ContentPresenter.RecognizesAccessKeyProperty, false); // literal text: '_' in model/chat names must display, not become an access key
            border.AppendChild(presenter);

            var focusRing = new FrameworkElementFactory(typeof(Border), "focusRing");
            focusRing.SetValue(Border.BorderThicknessProperty, new Thickness(2));
            focusRing.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            focusRing.SetValue(Border.MarginProperty, new Thickness(2));
            focusRing.SetValue(UIElement.IsHitTestVisibleProperty, false);
            focusRing.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            focusRing.SetResourceReference(Border.BorderBrushProperty,
                "B.AccentForeground");

            var root = new FrameworkElementFactory(typeof(Grid));
            root.AppendChild(border);
            root.AppendChild(focusRing);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = root };

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.92, "bd"));
            template.Triggers.Add(hover);

            var pressed = new Trigger
            { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.9, "bd"));
            template.Triggers.Add(pressed);

            var focused = new Trigger { Property = UIElement.IsKeyboardFocusedProperty, Value = true };
            var focusBrush = new Setter(Border.BorderBrushProperty, null, "bd");
            // DynamicResource so Light/Dark/HighContrast swaps recolour it.
            focusBrush.Value = new DynamicResourceExtension("B.Foreground");
            focused.Setters.Add(focusBrush);
            focused.Setters.Add(new Setter(Border.BorderThicknessProperty, new Thickness(2), "bd"));
            focused.Setters.Add(new Setter(UIElement.VisibilityProperty,
                Visibility.Visible, "focusRing"));
            template.Triggers.Add(focused);

            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "bd"));
            template.Triggers.Add(disabled);

            return template;
        }
    }
}
