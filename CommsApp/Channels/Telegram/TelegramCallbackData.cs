using Comms.Models;

namespace Comms.App.Channels.Telegram
{
    public static class TelegramCallbackData
    {
        // callback_data wire format is "<action>:<token>". The action is a single char so the
        // signed token keeps its full 62-byte budget (see CorrelationTokenService); the whole
        // payload stays well inside Telegram's 64-byte callback_data limit.
        public const char ConfirmAction = 'c';
        public const char DenyAction = 'd';
        private const char Separator = ':';

        public static string Encode(ApprovalOption option, string correlationToken)
        {
            ArgumentNullException.ThrowIfNull(option);

            var action = ActionFor(option);
            return string.Concat(action, Separator.ToString(), correlationToken);
        }

        public static bool TryDecode(string callbackData, out ApprovalOption option, out string correlationToken)
        {
            option = null;
            correlationToken = null;

            if (string.IsNullOrEmpty(callbackData) || callbackData.Length < 3 || callbackData[1] != Separator)
            {
                return false;
            }

            var mapped = OptionFor(callbackData[0]);
            if (mapped == null)
            {
                return false;
            }

            option = mapped;
            correlationToken = callbackData[2..];
            return true;
        }

        private static char ActionFor(ApprovalOption option) =>
            option.Id == YesNo.Deny.Id ? DenyAction : ConfirmAction;

        private static ApprovalOption OptionFor(char action) => action switch
        {
            ConfirmAction => YesNo.Confirm,
            DenyAction => YesNo.Deny,
            _ => null,
        };
    }
}
