using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ATKINSMEC
{
    // ROOMS LEFT UNCHECKED BY RULES - at the user's request (2026-12-15):
    // "make a rule window like the autovent to uncheck the elec. rooms and
    // IDF rooms automatically from the list". Electrical and IDF rooms are
    // protected some other way (or not at all), and were unticked by hand
    // after every listing.
    //
    //   - a RULE is words the room's NAME (or its NUMBER) contains, or
    //     equals - AUTOVENT's occupancy rules' matching, word for word
    //     (VENTOCCUPANCY.Tokens / Fits): every word of the rule starts a
    //     word of the name ("ELEC" finds ELEC., ELECTRICAL, ELEC RM, never
    //     SELECT or ELEVATOR); a word of one or two letters must BE one.
    //     "Equals": the same words, in order, nothing more.
    //   - a room any rule fits is listed UNCHECKED (Checked); the rest are
    //     checked as before. Nothing else changes: the room is listed, its
    //     layout worked out, and a tick puts it back.
    //   - the rules are the office's: built in (Defaults - ELEC and IDF),
    //     edited in the Room rules... window (SPRINKLERUNCHECKDIALOG)
    //     and kept on this PC, %AppData%\ATKINSMEC\sprinkler_uncheck.txt.
    //     A file with no rules in it means none (all removed on purpose).
    //   - A RULE'S ACTION (user, 2026-12-15, the sidewall proposal agreed):
    //     Uncheck, as above, or SIDEWALL - the room is listed with sidewall
    //     heads (SPRINKLERSIDEWALL). Each kind is decided on its own
    //     (RuleFor's sidewall); the file's fifth field says "sidewall".
    //
    // Revit-free; tested in tests\sprinklerruletest.
    public static class SPRINKLERUNCHECK
    {
        public class Rule
        {
            // The room NUMBER rather than its name
            public bool Number;

            // "Equals" rather than "contains"
            public bool Exact;

            public string Words = string.Empty;

            // Lists the room with sidewall heads rather than unchecked
            public bool Sidewall;

            public Rule Clone()
            {
                return new Rule { Number = Number, Exact = Exact, Words = Words, Sidewall = Sidewall };
            }
        }

        // ==================================================
        // Which rule a room takes
        // ==================================================

        // A name's words: letters and digits, upper case - "ELEC.RM" is
        // ELEC, RM. VENTOCCUPANCY.Tokens' rule.
        public static string[] Tokens(string text)
        {
            return Regex.Split((text ?? string.Empty).ToUpperInvariant(), "[^A-Z0-9]+")
                        .Where(t => t.Length > 0)
                        .ToArray();
        }

        // VENTOCCUPANCY.Fits' rule: every word of the rule starts a word of
        // the name, a word of one or two letters must BE one; "equals" is
        // the same words in the same order
        public static bool Fits(Rule rule, string[] name)
        {
            if (rule == null)
                return false;

            string[] words = Tokens(rule.Words);
            name = name ?? new string[0];

            if (words.Length == 0)
                return false;

            if (rule.Exact)
                return words.SequenceEqual(name);

            return words.All(w => name.Any(n => w.Length >= 3 ? n.StartsWith(w, StringComparison.Ordinal) : n == w));
        }

        // An "equals" rule before every "contains" rule
        private const int ExactFirst = 1000000;

        // The rule that unchecks a room (sidewall: that makes it sidewall),
        // or null: an "equals" rule first; else the one saying the most
        // about it (its words' length); then the first in the list. Any rule
        // of the kind that fits decides - the order only decides which one
        // the window names.
        public static Rule RuleFor(string name, string number, IEnumerable<Rule> rules, bool sidewall = false)
        {
            string[] nameWords = Tokens(name);
            string[] numberWords = Tokens(number);

            Rule best = null;
            int bestScore = -1;

            foreach (Rule rule in rules ?? Enumerable.Empty<Rule>())
            {
                if (rule == null || rule.Sidewall != sidewall || !Fits(rule, rule.Number ? numberWords : nameWords))
                    continue;

                int score = rule.Exact ? ExactFirst : Tokens(rule.Words).Sum(w => w.Length);

                if (score > bestScore)
                {
                    best = rule;
                    bestScore = score;
                }
            }

            return best;
        }

        // Listed checked - no rule fits it
        public static bool Checked(string name, string number, IEnumerable<Rule> rules)
        {
            return RuleFor(name, number, rules) == null;
        }

        // A ROOM ALREADY LISTED WHEN THE RULES CHANGE: a rule that now fits
        // it and did not before unchecks it; one that fitted and no longer
        // does checks it again; otherwise its tick stands (a person may
        // have checked an electrical room back on purpose)
        public static bool After(bool ticked, bool fittedBefore, bool fitsNow)
        {
            if (fitsNow && !fittedBefore)
                return false;

            if (fittedBefore && !fitsNow)
                return true;

            return ticked;
        }

        // What the window says about a rule: name contains "ELEC"
        public static string Say(Rule rule)
        {
            if (rule == null)
                return string.Empty;

            return (rule.Number ? "number " : "name ") + (rule.Exact ? "equals" : "contains") +
                   " \"" + (rule.Words ?? string.Empty).Trim() + "\"" +
                   (rule.Sidewall ? " - sidewall" : string.Empty);
        }

        // ==================================================
        // The built-in rules
        // ==================================================

        public static List<Rule> Defaults()
        {
            return new List<Rule>
            {
                // ELEC., ELECTRICAL ROOM, ELEC RM, LV ELECTRICAL
                new Rule { Words = "ELEC" },

                // IDF, IDF ROOM, IDF-01
                new Rule { Words = "IDF" }
            };
        }

        // ==================================================
        // The rules on this PC
        // ==================================================

        public static string DefaultPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "ATKINSMEC", "sprinkler_uncheck.txt");
            }
        }

        // The office's rules - or the built-in ones while none were saved.
        // A file that cannot be read is the same as none.
        public static List<Rule> Load(string path = null)
        {
            try
            {
                path = path ?? DefaultPath;

                if (File.Exists(path))
                    return Parse(File.ReadAllText(path));
            }
            catch
            {
                // the built-in rules, then
            }

            return Defaults();
        }

        public static bool Save(IList<Rule> rules, string path = null)
        {
            try
            {
                path = path ?? DefaultPath;

                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, Compose(rules), new UTF8Encoding(false));

                return true;
            }
            catch
            {
                return false;
            }
        }

        // Back to the built-in rules: the file goes
        public static void Forget(string path = null)
        {
            try
            {
                path = path ?? DefaultPath;

                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // nothing to forget
            }
        }

        public static string Compose(IEnumerable<Rule> rules)
        {
            var text = new StringBuilder();

            text.Append("# ATKINSMEC SPRINKLERS - rooms listed unchecked, or with sidewall heads, by name or number.\n");
            text.Append("# rule <tab> name|number <tab> words <tab> equals (blank: contains) <tab> sidewall (blank: uncheck)\n");

            foreach (Rule rule in rules ?? Enumerable.Empty<Rule>())
            {
                if (rule == null || Tokens(rule.Words).Length == 0)
                    continue;

                text.Append("rule\t")
                    .Append(rule.Number ? "number" : "name")
                    .Append('\t').Append(Clean(rule.Words))
                    .Append('\t').Append(rule.Exact ? "equals" : string.Empty)
                    .Append('\t').Append(rule.Sidewall ? "sidewall" : string.Empty)
                    .Append('\n');
            }

            return text.ToString();
        }

        public static List<Rule> Parse(string text)
        {
            var rules = new List<Rule>();

            foreach (string raw in (text ?? string.Empty).Split('\n'))
            {
                string[] f = raw.TrimEnd('\r').Split('\t');

                if (f.Length < 3 || f[0].Trim() != "rule" || Tokens(f[2]).Length == 0)
                    continue;

                rules.Add(new Rule
                {
                    Number = string.Equals(f[1].Trim(), "number", StringComparison.OrdinalIgnoreCase),
                    Words = f[2].Trim(),
                    Exact = f.Length > 3 && string.Equals(f[3].Trim(), "equals", StringComparison.OrdinalIgnoreCase),
                    Sidewall = f.Length > 4 && string.Equals(f[4].Trim(), "sidewall", StringComparison.OrdinalIgnoreCase)
                });
            }

            return rules;
        }

        private static string Clean(string text)
        {
            return (text ?? string.Empty).Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        // ==================================================
        // The linked models, not their placements
        // ==================================================

        // ONE ROW PER LINKED MODEL (user, same day: "also make it list the
        // links models itself not the link instances"), as AUTOVENT's
        // Fixtures dialog does (VENTFIXTUREDIALOG.ModelOf): a model is
        // every placement whose label starts with the same title -
        // RVTLINKSELECTION's labels are "title", or "title : which : where"
        // for a model placed more than once. Ticking the model takes every
        // placement; everything after the list still works on placements.
        public class LinkModel
        {
            public string Name = string.Empty;
            public List<long> Ids = new List<long>();

            public override string ToString()
            {
                return Ids.Count > 1
                    ? Name + "   (placed " + Ids.Count.ToString(CultureInfo.InvariantCulture) + " times)"
                    : Name;
            }
        }

        // The model a placement belongs to: the title its label starts with
        public static string ModelOf(string label)
        {
            string text = label ?? string.Empty;
            int cut = text.IndexOf(" : ", StringComparison.Ordinal);

            return (cut > 0 ? text.Substring(0, cut) : text).Trim();
        }

        // The placements (id, label) as models, sorted by name; each model's
        // placements in the order given
        public static List<LinkModel> Models(IEnumerable<KeyValuePair<long, string>> placements)
        {
            var models = new List<LinkModel>();
            var at = new Dictionary<string, LinkModel>(StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<long, string> placement in placements ?? Enumerable.Empty<KeyValuePair<long, string>>())
            {
                string name = ModelOf(placement.Value);
                LinkModel model;

                if (!at.TryGetValue(name, out model))
                {
                    model = new LinkModel { Name = name };
                    at[name] = model;
                    models.Add(model);
                }

                if (!model.Ids.Contains(placement.Key))
                    model.Ids.Add(placement.Key);
            }

            return models
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
