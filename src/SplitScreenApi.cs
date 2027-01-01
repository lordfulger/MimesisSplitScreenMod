namespace SplitScreen
{
    /// <summary>The small surface other mods may use.</summary>
    public static class SplitScreenApi
    {
        /// <summary>True while a second local player is in the game.</summary>
        public static bool Player2Active => P2Manager.Active;

        /// <summary>The placeholder Steam ID the host gave player 2 (not a real account); 0 if unknown.</summary>
        public static ulong Player2SteamId => P2Manager.Active ? P2Manager.FakeSteamID : 0UL;

        /// <summary>Player 2's controller while they are in; otherwise null.</summary>
        public static UnityEngine.InputSystem.Gamepad Player2Gamepad => P2Manager.Active ? InputIsolation.P2Pad : null;

        /// <summary>While true, player 2's controller does not move or act for their character (a menu is using it).</summary>
        public static bool BlockPlayer2Input { get => P2Input.Blocked; set => P2Input.Blocked = value; }

        /// <summary>True while player 2's own pause menu (Start) is open on their controller.</summary>
        public static bool Player2MenuOpen => P2Menu.Open;

        /// <summary>A mod window that belongs to player 2 (drawn by its owner in player 2's part of the screen); others are fitted to player 1's.</summary>
        public static object Player2Window { get; set; }

        /// <summary>Player 2's part of the screen in GUI pixels (origin top-left); the whole screen when not split.</summary>
        public static UnityEngine.Rect Player2ScreenRect => SplitView.Splitting ? SplitView.P2GuiRect : new UnityEngine.Rect(0f, 0f, UnityEngine.Screen.width, UnityEngine.Screen.height);

        /// <summary>The camera that draws player 2's part of the screen while split; otherwise null.</summary>
        public static UnityEngine.Camera Player2Camera => SplitView.Splitting ? SplitView.P2Camera : null;

        /// <summary>Player 2's actor id in the current scene, or 0.</summary>
        public static int Player2ActorId => P2Manager.Controller != null && P2Manager.Controller.Actor != null ? P2Manager.Controller.Actor.ActorID : 0;

        /// <summary>Extra entry for player 2's controller hints, e.g. "D-pad Up: your look".</summary>
        public static string ExtraKeyHint { get; set; }

        /// <summary>Text shown across the top of the screen while set; null or empty for none.</summary>
        public static string Banner { get; set; }
    }
}
