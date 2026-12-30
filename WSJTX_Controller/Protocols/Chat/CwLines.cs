using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace WSJTX_Controller
{
    // Puts received CW on separate lines (Jim, 2026-12-28): the decoder gives one long run of text.
    // Two lists the operator edits in Options > Chat Modes, one ending per line: endings that need a
    // pause after them, and ones that start a new line at once. A long silence starts one too.
    // Letters and digits match a whole word; a sign (? + = () matches a word that ends with it.
    // A long line goes on to the next one at a space, and at a CQ or DE once it has some length
    // (2026-12-29: contacts still ran on as one line). Those are Wrap, not an end: the message goes on.
    // No text is ever taken out.
    internal sealed class CwLines
    {
        internal const string PauseKey = "chatCwLineAfterPause", NowKey = "chatCwLineNow", SilenceKey = "chatCwLineSilence";
        internal const string DefaultPause = "K KN BK AR SK VA CL 73 EE AS QRZ AGN RPT UP B4 ? + (";
        internal const string DefaultNow = "BT =";
        internal const int DefaultSilence = 5, MaxSilence = 60;

        private List<string> _afterPause = Split(DefaultPause), _now = Split(DefaultNow);
        private int _silence = DefaultSilence;
        internal const char Wrap = '\v';
        private const int LongLine = 60, SomeText = 30;
        private bool _lineStart = true, _afterSpace;
        private int _length;
        private string _part = "";   // the start of a word that may be CQ or DE, until it is whole
        private string _word = "", _lastWord = "", _held = "";
        private DateTime _lastUtc = DateTime.MinValue;

        private static List<string> Split(string text) => (text ?? "").ToUpperInvariant()
            .Split(new[] { ' ', '\t', '\r', '\n', '|' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();

        // Never saved reads as blank, so an emptied list is saved as "|" and stays empty.
        internal static string Saved(string boxText)
        {
            var w = Split(boxText);
            return w.Count == 0 ? "|" : string.Join(" ", w);
        }

        internal static string BoxText(string saved, string fallback) =>
            string.Join(Environment.NewLine, Split(string.IsNullOrWhiteSpace(saved) ? fallback : saved));

        internal void Apply(Func<string, string> read)
        {
            _afterPause = Split(BoxText(read?.Invoke(PauseKey), DefaultPause));
            _now = Split(BoxText(read?.Invoke(NowKey), DefaultNow));
            _silence = ChatModes.Int(read, SilenceKey, 0, MaxSilence, DefaultSilence);
        }

        // The window's text is at the start of a line: cleared, or my own message was just added.
        internal void LineStarted()
        {
            _lineStart = true;
            _afterSpace = false;
            _length = 0;
            _word = _lastWord = "";
        }

        internal void Clear()
        {
            LineStarted();
            _held = _part = "";
            _lastUtc = DateTime.MinValue;
        }

        // Text held back for its next letters, when no more is coming.
        internal string Rest()
        {
            string rest = _held + _part;
            _held = _part = "";
            return rest;
        }

        // The decoder delivers text about every second or two, so a pause is longer than that,
        // and longer again for slow sending.
        private static double PauseSeconds(int wpm) => 2.0 + 10.0 / Math.Max(5, Math.Min(40, wpm > 0 ? wpm : 20));

        // The other station answering after an ending: shorter, since its word is known to be whole.
        private static double AnswerSeconds(int wpm) => 1.0 + 6.0 / Math.Max(5, Math.Min(40, wpm > 0 ? wpm : 20));

        private static bool IsSign(string entry) => !entry.Any(char.IsLetterOrDigit);
        private static bool Matches(List<string> list, string word) =>
            word.Length > 0 && list.Any(e => IsSign(e) ? word.EndsWith(e, StringComparison.Ordinal) : word == e);

        // Received text in, the same text with its line ends out.
        internal string Add(string text, DateTime nowUtc, int wpm)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (_part.Length > 0) { text = _part + text; _part = ""; }
            if (!_lineStart && !string.IsNullOrWhiteSpace(text) && (_afterSpace || char.IsWhiteSpace(text[0]))
                && (nowUtc - _lastUtc).TotalSeconds >= AnswerSeconds(wpm) && Matches(_afterPause, _word.Length > 0 ? _word : _lastWord))
            {
                _lastUtc = nowUtc;
                text = _held + text;
                _held = "";
                return EndLine() + Lines(text);
            }
            if (_held.Length > 0) { text = _held + text; _held = ""; }
            else if (string.IsNullOrWhiteSpace(text) || _lineStart || (nowUtc - _lastUtc).TotalSeconds < PauseSeconds(wpm))
            {
                if (!string.IsNullOrWhiteSpace(text)) _lastUtc = nowUtc;
                return Lines(text);
            }
            _lastUtc = nowUtc;
            // Text after a pause: a CQ starts its own line. Its C may come before its Q.
            string first = text.TrimStart().ToUpperInvariant();
            bool newWord = _afterSpace || char.IsWhiteSpace(text[0]);
            if (newWord && first == "C") { _held = text; return ""; }
            bool cq = newWord && first.StartsWith("CQ", StringComparison.Ordinal) && (first.Length == 2 || !char.IsLetterOrDigit(first[2]));
            return (cq ? EndLine() : "") + Lines(text);
        }

        // Called on the poll: what the quiet since the last text adds, "" for nothing.
        internal string Tick(DateTime nowUtc, int wpm)
        {
            double quiet = (nowUtc - _lastUtc).TotalSeconds;
            string held = "";
            if (_held.Length > 0)
            {
                if (quiet < PauseSeconds(wpm)) return "";
                held = Lines(_held);
                _held = "";
            }
            if (_part.Length > 0 && quiet >= PauseSeconds(wpm))
            {
                string part = _part;
                _part = "";
                held += Lines(part, whole: true);
            }
            if (_lineStart) return held;
            string last = _word.Length > 0 ? _word : _lastWord;
            if ((quiet >= PauseSeconds(wpm) && Matches(_afterPause, last)) || (_silence > 0 && quiet >= _silence)) return held + EndLine();
            return held;
        }

        private string EndLine()
        {
            LineStarted();
            return "\n";
        }

        private string WrapLine()
        {
            LineStarted();
            return Wrap.ToString();
        }

        // whole: nothing more is coming for the last word.
        private string Lines(string text, bool whole = false)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (_afterSpace && _length >= SomeText && (c == 'C' || c == 'c' || c == 'D' || c == 'd'))
                {
                    int end = i;
                    while (end < text.Length && !char.IsWhiteSpace(text[end])) end++;
                    string word = text.Substring(i, end - i).ToUpperInvariant();
                    if (end == text.Length && !whole && (word == "C" || word == "CQ" || word == "D" || word == "DE"))
                    {
                        _part = text.Substring(i);
                        return sb.ToString();
                    }
                    if ((word == "CQ" || word == "DE") && _lastWord != "CQ") sb.Append(WrapLine());
                }
                if (char.IsWhiteSpace(c))
                {
                    if (_lineStart) continue;
                    if (c == '\n' || Matches(_now, _word)) { sb.Append(EndLine()); continue; }
                    if (_word.Length > 0) _lastWord = _word;
                    _word = "";
                    if (_length >= LongLine) { sb.Append(WrapLine()); continue; }
                    _afterSpace = true;
                    _length++;
                    sb.Append(c);
                    continue;
                }
                sb.Append(c);
                _length++;
                _word += char.ToUpperInvariant(c);
                _lineStart = _afterSpace = false;
                // A sign ends the line where it is; a word waits for the space, so BTU is not BT.
                if (_now.Any(e => IsSign(e) && _word.EndsWith(e, StringComparison.Ordinal))) sb.Append(EndLine());
            }
            return sb.ToString();
        }
    }
}
