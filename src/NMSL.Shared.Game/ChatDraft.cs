using System.Text;

namespace NMSL.Shared
{
    /// <summary>
    /// Pure chat-draft editing used by the in-game chat (no Unity deps).
    /// Kept here so server tests can lock the behaviour.
    /// </summary>
    public static class ChatDraft
    {
        /// <summary>
        /// Apply one frame of <c>Input.inputString</c>-style characters to a draft.
        /// Handles backspace; ignores CR/LF/tab/control. Caps at <paramref name="maxChars"/>.
        /// </summary>
        public static string ApplyInputString(string draft, string inputString, int maxChars)
        {
            if (draft == null)
                draft = "";
            if (maxChars < 0)
                maxChars = 0;
            if (string.IsNullOrEmpty(inputString))
                return draft.Length > maxChars ? draft.Substring(0, maxChars) : draft;

            var sb = new StringBuilder(draft);
            for (int i = 0; i < inputString.Length; i++)
            {
                char c = inputString[i];
                if (c == '\b')
                {
                    if (sb.Length > 0)
                        sb.Length--;
                    continue;
                }
                if (c == '\n' || c == '\r' || c == '\t')
                    continue;
                if (char.IsControl(c))
                    continue;
                if (sb.Length < maxChars)
                    sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
