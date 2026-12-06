using System.IO.Compression;
using System.Text;

namespace AIAPdfEngine.Layout;

/// <summary>
/// Khmer line breaking at dictionary word boundaries: a port of ICU's <c>KhmerBreakEngine</c> (dictbe.cpp) with ICU's
/// Khmer word list (khmerdict.txt, © Unicode, Inc. and IBM, Unicode License V3 – see Resources/khmerdict-LICENSE.txt).
/// Chrome and iText (pdfCalligraph) break Khmer text this way, so lines end at the same words.
/// </summary>
internal static class KhmerWordBreaker
{
    // ICU dictbe.cpp constants
    private const int Lookahead = 3;               // KHMER_LOOKAHEAD: words in a row that are "good enough"
    private const int RootCombineThreshold = 3;    // never combine a non-word with a preceding word longer than this
    private const int PrefixCombineThreshold = 3;  // ... nor when the non-word shares this much prefix with a dictionary word
    private const int MinWordSpan = 4;             // KHMER_MIN_WORD * 2: not enough characters for two words
    private const int MaxCandidates = 20;          // POSSIBLE_WORD_LIST_MAX

    private static readonly Lazy<string[]> Words = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    private static string[] Load()
    {
        using var s = typeof(KhmerWordBreaker).Assembly.GetManifestResourceStream("AIAPdfEngine.Resources.khmerdict.txt.gz");
        if (s == null) return Array.Empty<string>();
        using var gz = new GZipStream(s, CompressionMode.Decompress);
        using var reader = new StreamReader(gz, Encoding.UTF8);
        var list = new List<string>(82000);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            line = line.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line[0] == '#') continue;
            int tab = line.IndexOfAny(new[] { '\t', ' ' });
            list.Add(tab > 0 ? line[..tab] : line);
        }
        var arr = list.Distinct(StringComparer.Ordinal).ToArray();
        Array.Sort(arr, StringComparer.Ordinal);
        return arr;
    }

    /// <summary>[[:Khmr:] &amp; [:LineBreak=SA:]]: the characters ICU hands to the dictionary.</summary>
    internal static bool IsDictionaryChar(char c) => c is >= '\u1780' and <= '\u17D3' or '\u17D7' or '\u17DC' or '\u17DD';
    /// <summary>fMarkSet: Khmer SA combining marks (and space): a word never ends before one.</summary>
    private static bool IsMark(char c) => c is >= '\u17B4' and <= '\u17D3' or '\u17DD' or ' ';
    private static bool IsBeginWord(char c) => c is >= '\u1780' and <= '\u17B3';
    private static bool IsEndWord(char c) => IsDictionaryChar(c) && c != '\u17D2';

    /// <summary>
    /// ICU UCharsDictionaryMatcher.matches: lengths of the dictionary words that start at <paramref name="start"/>
    /// (shortest first, at most 20) and the number of characters matched along the dictionary (one more than the longest
    /// common prefix when it fails).
    /// </summary>
    private static int Matches(string text, int start, int end, int[] lengths, out int prefix)
    {
        var words = Words.Value;
        int lo = 0, hi = words.Length, count = 0, matched = 0;
        for (int pos = start; pos < end; pos++)
        {
            char c = text[pos];
            int depth = pos - start;
            // narrow [lo, hi) to the words whose character at 'depth' is c (they are sorted, so they are contiguous)
            int a = lo, b = hi;
            while (a < b) { int m = (a + b) >> 1; if (CharAt(words[m], depth) < c) a = m + 1; else b = m; }
            int first = a;
            b = hi;
            while (a < b) { int m = (a + b) >> 1; if (CharAt(words[m], depth) <= c) a = m + 1; else b = m; }
            lo = first; hi = a;
            matched++;
            if (lo >= hi) break;                       // USTRINGTRIE_NO_MATCH
            bool isWord = words[lo].Length == depth + 1;
            if (isWord && count < MaxCandidates) lengths[count++] = depth + 1;
            if (isWord && hi - lo == 1) break;         // USTRINGTRIE_FINAL_VALUE: no longer word continues
        }
        prefix = matched;
        return count;
    }

    private static int CharAt(string w, int i) => i < w.Length ? w[i] : -1;

    /// <summary>ICU PossibleWord: the dictionary words starting at one position and which of them is chosen.</summary>
    private sealed class PossibleWord
    {
        private readonly int[] _lengths = new int[MaxCandidates];
        private int _count, _prefix, _offset = -1, _mark, _current;

        public int Candidates(string text, ref int pos, int end)
        {
            int start = pos;
            if (start != _offset)
            {
                _offset = start;
                _count = Matches(text, start, end, _lengths, out _prefix);
            }
            if (_count > 0) pos = start + _lengths[_count - 1];
            _current = _count - 1;
            _mark = _current;
            return _count;
        }

        public int AcceptMarked(ref int pos) { pos = _offset + _lengths[_mark]; return _lengths[_mark]; }
        public bool BackUp(ref int pos)
        {
            if (_current > 0) { pos = _offset + _lengths[--_current]; return true; }
            return false;
        }
        public int LongestPrefix => _prefix;
        public void MarkCurrent() => _mark = _current;
    }

    /// <summary>ICU KhmerBreakEngine::divideUpDictionaryRange: word ends inside [rangeStart, rangeEnd).</summary>
    private static void DivideRange(string text, int rangeStart, int rangeEnd, List<int> breaks)
    {
        if (rangeEnd - rangeStart < MinWordSpan) return;
        int before = breaks.Count;
        var words = new PossibleWord[Lookahead];
        for (int i = 0; i < Lookahead; i++) words[i] = new PossibleWord();
        int wordsFound = 0;
        int pos = rangeStart;
        while (pos < rangeEnd)
        {
            int current = pos;
            int wordLength = 0;
            int candidates = words[wordsFound % Lookahead].Candidates(text, ref pos, rangeEnd);
            if (candidates == 1)
            {
                wordLength = words[wordsFound % Lookahead].AcceptMarked(ref pos);
                wordsFound++;
            }
            else if (candidates > 1)
            {
                // take the candidate that is followed by the most dictionary words
                if (pos < rangeEnd)
                {
                    do
                    {
                        if (words[(wordsFound + 1) % Lookahead].Candidates(text, ref pos, rangeEnd) > 0)
                        {
                            words[wordsFound % Lookahead].MarkCurrent();
                            if (pos >= rangeEnd) goto foundBest;
                            do
                            {
                                if (words[(wordsFound + 2) % Lookahead].Candidates(text, ref pos, rangeEnd) > 0)
                                {
                                    words[wordsFound % Lookahead].MarkCurrent();
                                    goto foundBest;
                                }
                            } while (words[(wordsFound + 1) % Lookahead].BackUp(ref pos));
                        }
                    } while (words[wordsFound % Lookahead].BackUp(ref pos));
                }
            foundBest:
                wordLength = words[wordsFound % Lookahead].AcceptMarked(ref pos);
                wordsFound++;
            }

            // a short word (or none) followed by a non-word: skip to a plausible word start
            if (pos < rangeEnd && wordLength < RootCombineThreshold)
            {
                int probe = pos;
                if (words[wordsFound % Lookahead].Candidates(text, ref probe, rangeEnd) <= 0
                    && (wordLength == 0 || words[wordsFound % Lookahead].LongestPrefix < PrefixCombineThreshold))
                {
                    int remaining = rangeEnd - (current + wordLength);
                    int chars = 0;
                    pos = current + wordLength;
                    while (true)
                    {
                        char pc = text[pos++];
                        chars++;
                        remaining--;
                        if (remaining <= 0) break;
                        char uc = text[pos];
                        if (IsEndWord(pc) && IsBeginWord(uc))
                        {
                            int p2 = pos;
                            int n = words[(wordsFound + 1) % Lookahead].Candidates(text, ref p2, rangeEnd);
                            pos = current + wordLength + chars;
                            if (n > 0) break;
                        }
                    }
                    if (wordLength <= 0) wordsFound++;
                    wordLength += chars;
                }
                else pos = current + wordLength;
            }

            // never stop before a combining mark
            while (pos < rangeEnd && IsMark(text[pos])) { pos++; wordLength++; }

            if (wordLength > 0) breaks.Add(current + wordLength);
            else pos = Math.Max(pos, current + 1); // safety: always advance
        }
        // no break at the end of the range
        if (breaks.Count > before && breaks[^1] >= rangeEnd) breaks.RemoveAt(breaks.Count - 1);
    }

    /// <summary>
    /// Break opportunities in Khmer text (true at index i: a line may start at i), or null when the text has no Khmer
    /// letters. Inside runs of Khmer letters breaks fall on dictionary word boundaries; also after the Khmer punctuation
    /// that allows a break after it (khan ។, bariyoosan ៕, camnuc pii kuuh ៖, ៘, ៚) when a Khmer word follows directly.
    /// </summary>
    public static bool[]? BreakOpportunities(string text)
    {
        int startAt = -1;
        for (int i = 0; i < text.Length; i++) if (IsDictionaryChar(text[i])) { startAt = i; break; }
        if (startAt < 0) return null;
        var res = new bool[text.Length];
        var breaks = new List<int>();
        int k = startAt;
        while (k < text.Length)
        {
            if (!IsDictionaryChar(text[k]))
            {
                if (text[k] is '\u17D4' or '\u17D5' or '\u17D6' or '\u17D8' or '\u17DA' && k + 1 < text.Length && IsBeginWord(text[k + 1])) res[k + 1] = true;
                k++;
                continue;
            }
            int s = k;
            while (k < text.Length && IsDictionaryChar(text[k])) k++;
            breaks.Clear();
            DivideRange(text, s, k, breaks);
            foreach (var b in breaks) if (b > s && b < k) res[b] = true;
        }
        return res;
    }
}
