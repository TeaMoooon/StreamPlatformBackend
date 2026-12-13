namespace StreamPlatformBackend.Constants
{
    public static class UserSecurityActions
    {
        public const string LoginFailed = "login_failed";
        public const string LoginBlocked = "login_blocked";
        public const string Logout = "logout";
        public const string PasswordChanged = "password_changed";
        public const string SessionsRevoked = "sessions_revoked";
        public const string StreamKeyRotated = "stream_key_rotated";

        /// <summary>
        /// Empty input means every action. Unknown text is rejected.
        /// </summary>
        public static bool TryNormalize(string? action, out string? normalized)
        {
            if (string.IsNullOrWhiteSpace(action))
            {
                normalized = null;
                return true;
            }

            var value = action.Trim();
            if (value is LoginFailed or LoginBlocked or Logout or PasswordChanged or SessionsRevoked or StreamKeyRotated)
            {
                normalized = value;
                return true;
            }

            normalized = null;
            return false;
        }
    }

    public static class UserSecurityDetails
    {
        public const string OtherSessionsRevoked = "other_sessions_revoked";
        public const string AllSessionsRevoked = "all_sessions_revoked";
    }
}
