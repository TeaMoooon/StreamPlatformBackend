using System.Text.RegularExpressions;

namespace StreamPlatformBackend.Services
{
    public static class PasswordRules
    {
        public const int MinLength = 8;

        private static readonly HashSet<string> CommonPasswords = new(StringComparer.OrdinalIgnoreCase)
        {
            "password", "password1", "password12", "password123", "password1234",
            "12345678", "123456789", "1234567890", "qwerty123", "qwertyui", "qwerty1234",
            "11111111", "00000000", "abc12345", "abcd1234", "iloveyou", "admin123",
            "letmein1", "welcome1", "monkey12", "dragon12", "football", "baseball",
            "sunshine", "princess", "passw0rd", "zaq12wsx", "1q2w3e4r", "1qaz2wsx",
            "qazwsxed", "trustno1", "starwars", "whatever", "computer", "michael1",
            "jennifer", "jordan23", "harley12", "ranger12", "buster12", "soccer12",
            "hockey12", "killer12", "george12", "andrew12", "charlie1", "donald12",
            "mustang1", "access14", "master12", "shadow12", "ashley12", "bailey12",
            "pass1234", "p@ssw0rd", "qwerty12"
        };

        public static string? ValidateNewPassword(string? password)
        {
            if (string.IsNullOrWhiteSpace(password) || password.Length < MinLength)
                return "Пароль должен быть не короче 8 символов";

            if (!Regex.IsMatch(password, "[A-Za-zА-Яа-я]"))
                return "Пароль должен содержать хотя бы одну букву";

            if (!Regex.IsMatch(password, @"\d"))
                return "Пароль должен содержать хотя бы одну цифру";

            if (CommonPasswords.Contains(password.Trim()))
                return "Этот пароль слишком распространённый и легкий";

            return null;
        }
    }
}
