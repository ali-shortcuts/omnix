namespace OMNIX.Core.Ui
{
    /// <summary>
    /// Pane actions OMNIX itself offers in its in-pane menu.
    ///
    /// The task-pane title bar (the Office "Task Pane Options" dropdown
    /// arrow with Move / Resize / Close, plus the X close button) is
    /// owned by the Office host, not by the add-in: the supported VSTO
    /// surface (<c>Microsoft.Office.Tools.CustomTaskPane</c>) exposes
    /// only Control, DockPosition, DockPositionRestrict, Height, Title,
    /// Visible, Width and Window, and the underlying COM
    /// <c>_CustomTaskPane</c> adds only Application, ContentControl and
    /// Delete. There is no supported API, registry value or group
    /// policy to hide the dropdown arrow or the X, or to merge them
    /// into one button (see docs/ENGINEERING-PLAYBOOK.md, "Task-pane
    /// chrome is Office-owned"). OMNIX therefore does not subclass or
    /// otherwise hack Office's chrome windows; instead it mirrors the
    /// useful actions here, inside its own menu, using only the
    /// supported Visible / DockPosition properties. Resize stays the
    /// standard drag on the pane edge (Office-owned), and the Office X
    /// keeps working exactly as before.
    /// </summary>
    public enum PaneChromeAction
    {
        /// <summary>Hide the pane (same path as the Office X button).</summary>
        Close = 0,

        /// <summary>Dock the pane to the right side of the host window.</summary>
        DockRight = 1,

        /// <summary>Dock the pane to the left side of the host window.</summary>
        DockLeft = 2,

        /// <summary>Undock the pane into a floating window.</summary>
        Float = 3,
        ResetDefault = 4,
    }

    /// <summary>
    /// Pure-logic contract for the in-pane pane menu: the actions, in
    /// menu order, and the localization key for each label. Kept free
    /// of WPF and Office types so the contract tests can compile and
    /// pin it on any OS; the three host services translate each action
    /// to the supported CustomTaskPane properties.
    /// </summary>
    public static class PaneChrome
    {
        /// <summary>Localization key of the pane submenu itself.</summary>
        public const string MenuKey = "S.Pane.Menu";

        /// <summary>Menu order: Close first, then the dock choices.</summary>
        public static readonly PaneChromeAction[] MenuActions =
        {
            PaneChromeAction.Close,
            PaneChromeAction.DockRight,
            PaneChromeAction.DockLeft,
            PaneChromeAction.Float,
            PaneChromeAction.ResetDefault,
        };

        /// <summary>Localization key for an action's menu label.</summary>
        public static string LocalizationKey(PaneChromeAction action)
        {
            switch (action)
            {
                case PaneChromeAction.Close: return "S.Pane.Close";
                case PaneChromeAction.DockRight: return "S.Pane.DockRight";
                case PaneChromeAction.DockLeft: return "S.Pane.DockLeft";
                case PaneChromeAction.Float: return "S.Pane.Float";
                case PaneChromeAction.ResetDefault: return "S.Pane.Default";
                default: return MenuKey;
            }
        }

        /// <summary>True for actions that change the dock position.</summary>
        public static bool IsDockAction(PaneChromeAction action)
        {
            return action == PaneChromeAction.DockRight
                || action == PaneChromeAction.DockLeft
                || action == PaneChromeAction.Float;
        }
    }
}
