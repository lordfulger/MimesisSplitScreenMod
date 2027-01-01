using System;

namespace SplitScreen
{
    /// <summary>
    /// While a scope is open, game code that runs is acting on behalf of player 2:
    /// packets go out on player 2's session and input reads come from player 2's controller.
    /// Main thread only.
    /// </summary>
    internal static class P2Context
    {
        private static int _depth;
        private static int _avatarDepth;

        public static bool Active => _depth > 0;

        /// <summary>True while player 2's body should answer "am I the local avatar?" with yes.</summary>
        public static bool ActAsAvatar => _avatarDepth > 0;

        /// <summary>
        /// True while the game is being told about something player 2 did (an object changing state
        /// because of them): "who is the local player?" then answers player 2, so the follow-up the
        /// game reserves for the player who did it happens for player 2 too.
        /// </summary>
        public static bool AnswerAsPlayer2;

        public static Scope Enter(bool actAsAvatar = false)
        {
            _depth++;
            if (actAsAvatar) _avatarDepth++;
            return new Scope(actAsAvatar);
        }

        public readonly struct Scope : IDisposable
        {
            private readonly bool _avatar;
            public Scope(bool avatar) { _avatar = avatar; }
            public void Dispose()
            {
                if (_depth > 0) _depth--;
                if (_avatar && _avatarDepth > 0) _avatarDepth--;
            }
        }
    }
}
