using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Resonance
{
    /// <summary>
    /// Works out song and artist from what a web video is called, such as "Artist - Song (Official Video)" on the
    /// channel "ArtistVEVO". Titles that are already clean come out unchanged.
    /// </summary>
    static class WebTitle
    {
        const RegexOptions I = RegexOptions.IgnoreCase;
        // Says something about the video, not about the song
        const string Extra = @"\b(official|video|audio|lyrics?|visuali[sz]er|hd|hq|uhd|4k|8k|1080p|720p|mv|explicit|clean version|remaster(ed)?|with lyrics|color coded|out now|subtitles|letra)\b|\bm/v\b";
        // Another recording: its lyrics can be timed differently, so this stays in the title
        const string Version = @"\b(live|remix|mix|cover|acoustic|sped|slowed|reverb|nightcore|edit|instrumental|karaoke|demo|unplugged|session|version|remaster(ed)?|extended)\b";
        const string Ending = @"[\s\-–—|:,]+((the )?official\s+(music\s+|lyrics?\s+|hd\s+)?(video|audio|visuali[sz]er|mv|m/v)|official|music video|lyrics? video|(with )?lyrics|m/v|mv|hd|hq|4k)\s*$";

        public static void Clean(ref string title, ref string artist)
        {
            string t = (title ?? "").Trim(), by = (artist ?? "").Trim();
            bool song = Regex.IsMatch(by, @"\s-\s+Topic$", I); // YouTube's own song pages: the title is only the song
            by = Channel(by);

            string bare = Regex.Replace(t, @"\s*[\(\[【]([^\)\]】]*)[\)\]】]", m =>
                Regex.IsMatch(m.Groups[1].Value, Extra, I) && !Regex.IsMatch(Regex.Replace(m.Groups[1].Value, @"clean version|remaster(ed)?|(official|lyrics?|album|explicit|video|audio) version", "", I), Version, I) ? "" : m.Value);
            // "Song | Official Video | Album": drop the parts that only describe the video
            var parts = Regex.Split(bare, @"\s+[|｜]\s+|\s+//\s+");
            bare = string.Join(" | ", parts.Where((p, i) => i == 0 || !Regex.IsMatch(p, Extra, I) || Regex.IsMatch(p, Version, I)));
            for (int i = 0; i < 3; i++) bare = Regex.Replace(bare, Ending, "", I);
            bare = bare.Trim();
            bool video = bare != t;

            if (!song)
            {
                var d = Regex.Match(bare, @"^(.+?)\s+[-–—]\s+(.+)$");
                if (d.Success)
                {
                    string a = d.Groups[1].Value.Trim(), b = d.Groups[2].Value.Trim();
                    if (Same(b, by) && !Same(a, by)) { bare = a; by = b; }                              // Song - Artist
                    else if (Same(a, by) || !Regex.IsMatch(b, @"^[^\(\[]*" + Version, I)) { by = a; bare = b; } // Artist - Song, but not Song - Live
                }
                else if (video)
                {
                    // Artist 'Song' Official MV
                    var q = Regex.Match(bare, "^(.+?)\\s+[\"“‘'](.+)[\"”’']\\s*$");
                    if (q.Success) { by = q.Groups[1].Value.Trim(); bare = q.Groups[2].Value.Trim(); }
                }
            }
            bare = Regex.Replace(bare, @"\s+(ft|feat|featuring)\.?\s+[^\(\[]+", " ", I).Trim();
            by = Regex.Replace(by, @"\s*[\(\[]?\b(ft|feat|featuring)\.?\s.*$", "", I).Trim();
            var whole = Regex.Match(bare, "^[\"“](.+)[\"”]$");
            if (whole.Success) bare = whole.Groups[1].Value.Trim();
            if (bare != "") title = bare;
            if (by != "") artist = by;
        }

        static string Channel(string c)
        {
            c = Regex.Replace(c, @"\s+-\s+Topic$", "", I);
            var v = Regex.Match(c, @"^(.+?)\s*VEVO$", I);
            if (v.Success) c = Regex.Replace(v.Groups[1].Value, @"(?<=\p{Ll})(?=\p{Lu})", " "); // ArcticMonkeysVEVO
            return Regex.Replace(c, @"\s+Official(\s+(Channel|YouTube.*))?$", "", I).Trim();
        }

        static string Letters(string s) { return new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant(); }
        static bool Same(string part, string channel)
        {
            string p = Letters(Regex.Replace(part, @"\s+(ft|feat|featuring)\.?\s.*$", "", I)), c = Letters(channel);
            return p.Length > 1 && c.Length > 1 && (p == c || (c.Length > 3 && p.StartsWith(c)) || (p.Length > 3 && c.StartsWith(p)));
        }
    }
}
