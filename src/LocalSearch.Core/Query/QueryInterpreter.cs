using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LocalSearch.Core.Model;
using LocalSearch.Core.Text;

namespace LocalSearch.Core.Query;

/// <summary>
/// Deterministic, instant interpretation of a search request (English + Chinese). Handles explicit
/// syntax (<c>ext:pdf type:image after:2018 in:"Work" "exact phrase" -excluded</c>) and common
/// natural-language phrasing ("help me find photos of a dog on the beach from last summer").
/// </summary>
public sealed partial class QueryInterpreter
{
    public const int MaxQueryLength = 512;

    private readonly Func<DateOnly> _today;

    public QueryInterpreter(Func<DateOnly>? today = null)
    {
        _today = today ?? (() => DateOnly.FromDateTime(DateTime.Now));
    }

    public QueryPlan Interpret(string? raw)
    {
        var text = Normalize(raw ?? string.Empty);
        var st = new State(text);

        ExtractExplicitSyntax(st);
        var nl = st.Rest.ToLowerInvariant();
        nl = StripFiller(nl, st);
        nl = ExtractSize(nl, st);
        nl = ExtractDates(nl, st);
        nl = ExtractSort(nl, st);
        nl = ExtractFolder(nl, st);
        var beforeKinds = CleanRemainder(nl);
        nl = ExtractKinds(nl, st);
        nl = CleanRemainder(nl);

        // A lone document-ish word ("reports", "notes", "papers") is more likely a name than a filter.
        if (nl.Length == 0 && !st.SawNaturalLanguage && st.Date is null && st.Folder is null && st.Extensions.Count == 0
            && Words(beforeKinds).Count == 1 && !st.Kinds.Overlaps([ItemKind.Image, ItemKind.Video, ItemKind.Audio, ItemKind.Folder]))
        {
            st.Kinds.Clear();
            nl = beforeKinds;
        }

        var terms = new List<string>(st.Terms);
        var remainderWords = Words(nl);
        var contentWords = remainderWords.Where(w => !StopWords.Contains(w)).ToList();
        var cjk = TextNormalizer.ContainsCjk(nl);
        var filenameish = remainderWords.Count == 1 && FilenameLike().IsMatch(nl);

        var natural = st.SawNaturalLanguage
            || contentWords.Count >= 3
            || remainderWords.Count >= 4
            || (st.Kinds.Contains(ItemKind.Image) && contentWords.Count > 0)
            || (cjk && st.SawNaturalLanguage);

        string? semantic = null;
        if (!filenameish && nl.Length > 0 && nl.Any(char.IsLetter))
        {
            semantic = nl;
        }

        foreach (var w in natural ? contentWords : remainderWords)
        {
            if (!terms.Contains(w, StringComparer.Ordinal))
            {
                terms.Add(w);
            }
        }

        var confidence = 1.0;
        if (natural && contentWords.Count > 6)
        {
            confidence = Math.Min(confidence, 0.6);
        }

        if (cjk && semantic is not null)
        {
            confidence = Math.Min(confidence, 0.5); // the LLM can translate for the image model
        }

        if (NegationOrComplex().IsMatch(nl))
        {
            confidence = Math.Min(confidence, 0.4);
        }

        var chips = BuildChips(st, semantic);
        return new QueryPlan
        {
            Raw = text,
            Terms = terms.Take(16).ToArray(),
            Phrases = st.Phrases.Take(8).ToArray(),
            Excluded = st.Excluded.Take(8).ToArray(),
            Kinds = st.Kinds,
            Extensions = st.Extensions,
            Date = st.Date,
            Folder = st.Folder,
            MinSize = st.MinSize,
            MaxSize = st.MaxSize,
            SemanticText = semantic,
            Sort = st.Sort,
            IsNatural = natural,
            Confidence = confidence,
            Chips = chips,
        };
    }

    private static List<PlanChip> BuildChips(State st, string? semantic)
    {
        var chips = new List<PlanChip>();
        foreach (var k in st.Kinds.Order())
        {
            chips.Add(new PlanChip(ChipType.Kind, KindLabel(k), k.ToString().ToLowerInvariant()));
        }

        foreach (var e in st.Extensions.Order(StringComparer.Ordinal))
        {
            chips.Add(new PlanChip(ChipType.Extension, "." + e, e));
        }

        if (st.Date is { } d)
        {
            chips.Add(new PlanChip(ChipType.Date, d.Describe()));
        }

        if (st.Folder is { } f)
        {
            chips.Add(new PlanChip(ChipType.Folder, f, f));
        }

        if (st.MinSize is { } min)
        {
            chips.Add(new PlanChip(ChipType.Size, "> " + FormatSize(min)));
        }

        if (st.MaxSize is { } max)
        {
            chips.Add(new PlanChip(ChipType.Size, "< " + FormatSize(max)));
        }

        if (st.Sort != SortOrder.Relevance)
        {
            chips.Add(new PlanChip(ChipType.Sort, st.Sort.ToString().ToLowerInvariant()));
        }

        foreach (var x in st.Excluded)
        {
            chips.Add(new PlanChip(ChipType.Exclude, "not " + x, x));
        }

        if (semantic is not null)
        {
            chips.Add(new PlanChip(ChipType.Semantic, semantic, semantic));
        }

        return chips;
    }

    /// <summary>Rebuilds the visible chips for a plan (e.g. after the LLM planner refined it).</summary>
    public static IReadOnlyList<PlanChip> ChipsFor(QueryPlan p)
    {
        var st = new State(p.Raw) { Date = p.Date, Folder = p.Folder, MinSize = p.MinSize, MaxSize = p.MaxSize, Sort = p.Sort };
        foreach (var k in p.Kinds)
        {
            st.Kinds.Add(k);
        }

        foreach (var e in p.Extensions)
        {
            st.Extensions.Add(e);
        }

        st.Excluded.AddRange(p.Excluded);
        return BuildChips(st, p.SemanticText);
    }

    public static string KindLabel(ItemKind k) => k switch
    {
        ItemKind.Image => "Images",
        ItemKind.Video => "Videos",
        ItemKind.Audio => "Audio",
        ItemKind.Document => "Documents",
        ItemKind.Spreadsheet => "Spreadsheets",
        ItemKind.Presentation => "Presentations",
        ItemKind.Code => "Code",
        ItemKind.Archive => "Archives",
        ItemKind.Folder => "Folders",
        ItemKind.Email => "Email",
        ItemKind.Executable => "Programs",
        _ => "Other",
    };

    private static string FormatSize(long bytes) => bytes >= 1L << 30
        ? (bytes / (double)(1L << 30)).ToString("0.#", CultureInfo.InvariantCulture) + " GB"
        : bytes >= 1L << 20 ? (bytes / (double)(1L << 20)).ToString("0.#", CultureInfo.InvariantCulture) + " MB"
        : (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB";

    private static string Normalize(string s)
    {
        s = s.Normalize(NormalizationForm.FormKC);
        if (s.Length > MaxQueryLength)
        {
            s = s[..MaxQueryLength];
        }

        s = s.Replace('“', '"').Replace('”', '"').Replace('＂', '"').Replace('，', ',').Replace('。', ' ').Replace('？', ' ').Replace('！', ' ');
        return Whitespace().Replace(s, " ").Trim();
    }

    // ---------------------------------------------------------------- explicit syntax

    private static void ExtractExplicitSyntax(State st)
    {
        var s = st.Rest;
        s = ExplicitField().Replace(s, m =>
        {
            var key = m.Groups["key"].Value.ToLowerInvariant();
            var value = m.Groups["value"].Value.Trim('"');
            var negated = m.Groups["neg"].Success;
            if (value.Length == 0)
            {
                return " ";
            }

            switch (key)
            {
                case "ext":
                case "extension":
                    foreach (var e in value.Split(',', StringSplitOptions.RemoveEmptyEntries))
                    {
                        st.Extensions.Add(FileKinds.Normalize(e));
                    }

                    return " ";
                case "type":
                case "kind":
                    if (KindWords.TryGetValue(value.ToLowerInvariant(), out var kinds))
                    {
                        foreach (var k in kinds)
                        {
                            st.Kinds.Add(k);
                        }
                    }
                    else if (value.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        st.Extensions.Add("pdf");
                    }

                    return " ";
                case "in":
                case "folder":
                case "path":
                    st.Folder = value;
                    return " ";
                case "after":
                case "since":
                    if (TryParseDateValue(value, out var a1, out var a2))
                    {
                        st.Date = new DateRange(key == "after" ? a2.AddDays(1) : a1, st.Date?.To);
                    }

                    return " ";
                case "before":
                case "until":
                    if (TryParseDateValue(value, out var b1, out var b2))
                    {
                        st.Date = new DateRange(st.Date?.From, key == "before" ? b1.AddDays(-1) : b2);
                    }

                    return " ";
                case "date":
                case "year":
                case "on":
                    if (TryParseDateValue(value, out var d1, out var d2))
                    {
                        st.Date = new DateRange(d1, d2);
                    }

                    return " ";
                case "size":
                    ParseSizeExpression(value, st);
                    return " ";
                case "sort":
                    st.Sort = value.ToLowerInvariant() switch
                    {
                        "new" or "newest" or "recent" => SortOrder.Newest,
                        "old" or "oldest" => SortOrder.Oldest,
                        "size" or "largest" or "big" => SortOrder.Largest,
                        "name" => SortOrder.Name,
                        _ => SortOrder.Relevance,
                    };
                    return " ";
                default:
                    return negated ? m.Value : m.Value;
            }
        });

        s = QuotedPhrase().Replace(s, m =>
        {
            var p = m.Groups[1].Value.Trim();
            if (p.Length > 0)
            {
                st.Phrases.Add(p.ToLowerInvariant());
            }

            return " ";
        });

        s = ExcludedTerm().Replace(s, m =>
        {
            st.Excluded.Add(m.Groups[1].Value.ToLowerInvariant());
            return " ";
        });

        st.Rest = Whitespace().Replace(s, " ").Trim();
    }

    private static bool TryParseDateValue(string v, out DateOnly from, out DateOnly to)
    {
        from = default;
        to = default;
        if (int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is >= 1970 and <= 2100)
        {
            from = new DateOnly(year, 1, 1);
            to = new DateOnly(year, 12, 31);
            return true;
        }

        if (DateOnly.TryParseExact(v, ["yyyy-MM", "yyyy/MM", "yyyy.MM"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
        {
            from = month;
            to = month.AddMonths(1).AddDays(-1);
            return true;
        }

        if (DateOnly.TryParseExact(v, ["yyyy-MM-dd", "yyyy/MM/dd", "yyyy.MM.dd", "yyyyMMdd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            from = to = day;
            return true;
        }

        return false;
    }

    private static void ParseSizeExpression(string v, State st)
    {
        var m = SizeValue().Match(v);
        if (!m.Success)
        {
            return;
        }

        var bytes = ToBytes(m.Groups["n"].Value, m.Groups["u"].Value);
        if (m.Groups["op"].Value == "<")
        {
            st.MaxSize = bytes;
        }
        else
        {
            st.MinSize = bytes;
        }
    }

    private static long ToBytes(string number, string unit)
    {
        var n = double.Parse(number, CultureInfo.InvariantCulture);
        var mult = unit.ToLowerInvariant() switch
        {
            "k" or "kb" => 1024d,
            "m" or "mb" or "" => 1024d * 1024,
            "g" or "gb" => 1024d * 1024 * 1024,
            _ => 1024d * 1024,
        };
        return (long)(n * mult);
    }

    // ---------------------------------------------------------------- natural language

    private static string StripFiller(string s, State st)
    {
        for (var i = 0; i < 4; i++)
        {
            var before = s;
            s = LeadingFillerEn().Replace(s, string.Empty).TrimStart();
            s = LeadingFillerZh().Replace(s, string.Empty).TrimStart();
            if (before == s)
            {
                break;
            }

            st.SawNaturalLanguage = true;
        }

        return s;
    }

    private static string ExtractSize(string s, State st) =>
        SizePhrase().Replace(s, m =>
        {
            var bytes = ToBytes(m.Groups["n"].Value, m.Groups["u"].Value);
            var op = m.Groups["op"].Value;
            if (op.StartsWith("small", StringComparison.Ordinal) || op.StartsWith("less", StringComparison.Ordinal) || op == "under" || op == "below")
            {
                st.MaxSize = bytes;
            }
            else
            {
                st.MinSize = bytes;
            }

            st.SawNaturalLanguage = true;
            return " ";
        });

    private string ExtractDates(string s, State st)
    {
        var today = _today();

        s = RelativeDateEn().Replace(s, m =>
        {
            var r = ResolveRelativeEn(m.Groups["what"].Value, today);
            if (r is null)
            {
                return m.Value;
            }

            st.Date = r;
            st.SawNaturalLanguage = true;
            return " ";
        });

        s = AgoEn().Replace(s, m =>
        {
            var n = ParseSmallNumber(m.Groups["n"].Value);
            if (n is null)
            {
                return m.Value;
            }

            var unit = m.Groups["u"].Value;
            st.Date = unit.StartsWith("year", StringComparison.Ordinal) ? new DateRange(new DateOnly(today.Year - n.Value, 1, 1), new DateOnly(today.Year - n.Value, 12, 31))
                : unit.StartsWith("month", StringComparison.Ordinal) ? MonthRange(today.AddMonths(-n.Value))
                : unit.StartsWith("week", StringComparison.Ordinal) ? new DateRange(today.AddDays(-7 * n.Value - 3), today.AddDays(-7 * n.Value + 3))
                : new DateRange(today.AddDays(-n.Value), today.AddDays(-n.Value));
            st.SawNaturalLanguage = true;
            return " ";
        });

        s = SeasonYearEn().Replace(s, m =>
        {
            var season = m.Groups["season"].Value;
            var year = m.Groups["year"].Success ? int.Parse(m.Groups["year"].Value, CultureInfo.InvariantCulture)
                : m.Groups["last"].Success ? today.Year - 1 : today.Year;
            st.Date = SeasonRange(season, year);
            st.SawNaturalLanguage = true;
            return " ";
        });

        s = MonthYearEn().Replace(s, m =>
        {
            var month = MonthIndex(m.Groups["month"].Value);
            if (month == 0)
            {
                return m.Value;
            }

            var year = m.Groups["year"].Success ? int.Parse(m.Groups["year"].Value, CultureInfo.InvariantCulture)
                : (month <= today.Month ? today.Year : today.Year - 1);
            st.Date = MonthRange(new DateOnly(year, month, 1));
            st.SawNaturalLanguage = true;
            return " ";
        });

        s = YearRangeEn().Replace(s, m =>
        {
            var y1 = int.Parse(m.Groups["y1"].Value, CultureInfo.InvariantCulture);
            var y2 = int.Parse(m.Groups["y2"].Value, CultureInfo.InvariantCulture);
            if (y2 < y1)
            {
                (y1, y2) = (y2, y1);
            }

            st.Date = new DateRange(new DateOnly(y1, 1, 1), new DateOnly(y2, 12, 31));
            st.SawNaturalLanguage = true;
            return " ";
        });

        s = YearWithPrepositionEn().Replace(s, m =>
        {
            var y = int.Parse(m.Groups["year"].Value, CultureInfo.InvariantCulture);
            var prep = m.Groups["prep"].Value;
            st.Date = prep switch
            {
                "after" or "since" => new DateRange(prep == "after" ? new DateOnly(y + 1, 1, 1) : new DateOnly(y, 1, 1), null),
                "before" => new DateRange(null, new DateOnly(y - 1, 12, 31)),
                _ => new DateRange(new DateOnly(y, 1, 1), new DateOnly(y, 12, 31)),
            };
            st.SawNaturalLanguage = true;
            return " ";
        });

        // Chinese: 2018年3月 / 2018年 / 去年 / 今年 / 前年 / 上个月 / 三年前 / 去年夏天
        s = ZhYearMonth().Replace(s, m =>
        {
            var y = int.Parse(m.Groups["y"].Value, CultureInfo.InvariantCulture);
            if (m.Groups["m"].Success)
            {
                var mo = int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture);
                if (mo is >= 1 and <= 12)
                {
                    st.Date = MonthRange(new DateOnly(y, mo, 1));
                }
            }
            else
            {
                st.Date = new DateRange(new DateOnly(y, 1, 1), new DateOnly(y, 12, 31));
            }

            st.SawNaturalLanguage = true;
            return " ";
        });

        s = ZhRelative().Replace(s, m =>
        {
            var w = m.Groups["w"].Value;
            var seasonZh = m.Groups["season"].Success ? m.Groups["season"].Value : null;
            int? year = w switch
            {
                "今年" => today.Year,
                "去年" => today.Year - 1,
                "前年" => today.Year - 2,
                _ => null,
            };
            DateRange? range = w switch
            {
                "今天" => new DateRange(today, today),
                "昨天" => new DateRange(today.AddDays(-1), today.AddDays(-1)),
                "前天" => new DateRange(today.AddDays(-2), today.AddDays(-2)),
                "本周" or "这周" or "这个星期" => new DateRange(today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), today),
                "上周" or "上个星期" => new DateRange(today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 7), today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 1)),
                "这个月" or "本月" => MonthRange(new DateOnly(today.Year, today.Month, 1)),
                "上个月" or "上月" => MonthRange(new DateOnly(today.Year, today.Month, 1).AddMonths(-1)),
                "最近" => new DateRange(today.AddDays(-30), today),
                _ => year is { } y ? new DateRange(new DateOnly(y, 1, 1), new DateOnly(y, 12, 31)) : null,
            };
            if (seasonZh is not null && year is { } sy)
            {
                range = SeasonRange(seasonZh switch { "春天" or "春季" => "spring", "夏天" or "夏季" => "summer", "秋天" or "秋季" => "autumn", _ => "winter" }, sy);
            }

            if (range is null)
            {
                return m.Value;
            }

            st.Date = range;
            st.SawNaturalLanguage = true;
            return " ";
        });

        s = ZhAgo().Replace(s, m =>
        {
            var n = ParseSmallNumber(m.Groups["n"].Value);
            if (n is null)
            {
                return m.Value;
            }

            st.Date = m.Groups["u"].Value switch
            {
                "年" => new DateRange(new DateOnly(today.Year - n.Value, 1, 1), new DateOnly(today.Year - n.Value, 12, 31)),
                "个月" or "月" => MonthRange(new DateOnly(today.Year, today.Month, 1).AddMonths(-n.Value)),
                _ => new DateRange(today.AddDays(-n.Value), today.AddDays(-n.Value)),
            };
            st.SawNaturalLanguage = true;
            return " ";
        });

        return s;
    }

    private static DateRange? ResolveRelativeEn(string what, DateOnly today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return what switch
        {
            "today" => new DateRange(today, today),
            "yesterday" => new DateRange(today.AddDays(-1), today.AddDays(-1)),
            "this week" => new DateRange(monday, today),
            "last week" => new DateRange(monday.AddDays(-7), monday.AddDays(-1)),
            "this month" => MonthRange(new DateOnly(today.Year, today.Month, 1)),
            "last month" => MonthRange(new DateOnly(today.Year, today.Month, 1).AddMonths(-1)),
            "this year" => new DateRange(new DateOnly(today.Year, 1, 1), new DateOnly(today.Year, 12, 31)),
            "last year" => new DateRange(new DateOnly(today.Year - 1, 1, 1), new DateOnly(today.Year - 1, 12, 31)),
            "recently" or "recent" or "lately" => new DateRange(today.AddDays(-30), today),
            _ => null,
        };
    }

    private static DateRange MonthRange(DateOnly anyDayInMonth)
    {
        var first = new DateOnly(anyDayInMonth.Year, anyDayInMonth.Month, 1);
        return new DateRange(first, first.AddMonths(1).AddDays(-1));
    }

    private static DateRange SeasonRange(string season, int year) => season switch
    {
        "spring" => new DateRange(new DateOnly(year, 3, 1), new DateOnly(year, 5, 31)),
        "summer" => new DateRange(new DateOnly(year, 6, 1), new DateOnly(year, 8, 31)),
        "autumn" or "fall" => new DateRange(new DateOnly(year, 9, 1), new DateOnly(year, 11, 30)),
        _ => new DateRange(new DateOnly(year, 12, 1), new DateOnly(year + 1, 2, DateTime.IsLeapYear(year + 1) ? 29 : 28)),
    };

    private static int MonthIndex(string m) => m.Length < 3 ? 0 : m[..3] switch
    {
        "jan" => 1, "feb" => 2, "mar" => 3, "apr" => 4, "may" => 5, "jun" => 6,
        "jul" => 7, "aug" => 8, "sep" => 9, "oct" => 10, "nov" => 11, "dec" => 12, _ => 0,
    };

    private static int? ParseSmallNumber(string s)
    {
        if (int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
        {
            return n is > 0 and < 100 ? n : null;
        }

        return s switch
        {
            "a" or "an" or "one" or "一" => 1,
            "two" or "couple of" or "a couple of" or "二" or "两" => 2,
            "three" or "few" or "a few" or "三" => 3,
            "four" or "四" => 4,
            "five" or "五" => 5,
            "six" or "六" => 6,
            "seven" or "七" => 7,
            "eight" or "八" => 8,
            "nine" or "九" => 9,
            "ten" or "十" => 10,
            _ => null,
        };
    }

    private static string ExtractSort(string s, State st)
    {
        var m = SortWords().Match(s);
        if (!m.Success)
        {
            return s;
        }

        st.Sort = m.Groups[1].Value switch
        {
            "oldest" or "earliest" or "最早" => SortOrder.Oldest,
            "largest" or "biggest" or "最大" => SortOrder.Largest,
            _ => SortOrder.Newest,
        };
        st.SawNaturalLanguage = true;
        return s.Remove(m.Index, m.Length);
    }

    private static string ExtractFolder(string s, State st)
    {
        var m = FolderPhraseEn().Match(s);
        if (!m.Success)
        {
            m = FolderPhraseZh().Match(s);
        }

        if (!m.Success)
        {
            return s;
        }

        st.Folder = m.Groups["name"].Value.Trim().Trim('"', '\'');
        st.SawNaturalLanguage = true;
        return s.Remove(m.Index, m.Length);
    }

    private static string ExtractKinds(string s, State st)
    {
        // Screenshots and selfies are visual concepts: keep the word for the image model.
        s = KindPhraseEn().Replace(s, m =>
        {
            var word = m.Groups["kind"].Value;
            // "a microscope image of cells", "a group photo of people": the kind word is part of the
            // description. Record the kind but keep the words for the semantic text.
            var before = m.Index > 0 ? s[..m.Index].TrimEnd() : string.Empty;
            var prevWord = before.Length == 0 ? string.Empty : before[(before.LastIndexOf(' ') + 1)..];
            var embedded = !m.Groups["det"].Success && prevWord.Length > 0 && !StopWords.Contains(prevWord) && prevWord.All(char.IsLetter)
                && !word.StartsWith("pdf", StringComparison.Ordinal) && !word.StartsWith("word", StringComparison.Ordinal);
            if (embedded && (KindWords.TryGetValue(word, out var embeddedKinds) || KindWords.TryGetValue(word.TrimEnd('s'), out embeddedKinds)))
            {
                foreach (var k in embeddedKinds)
                {
                    st.Kinds.Add(k);
                }

                return m.Value;
            }

            if (!KindWords.TryGetValue(word, out var kinds) && !KindWords.TryGetValue(word.TrimEnd('s'), out kinds))
            {
                return m.Value;
            }

            foreach (var k in kinds)
            {
                st.Kinds.Add(k);
            }

            if (word.StartsWith("pdf", StringComparison.Ordinal))
            {
                st.Extensions.Add("pdf");
                st.Kinds.Clear();
            }
            else if (word.StartsWith("word", StringComparison.Ordinal) || word == "docx")
            {
                st.Extensions.Add("docx");
                st.Extensions.Add("doc");
                st.Kinds.Clear();
            }

            st.SawNaturalLanguage |= m.Groups["det"].Success || m.Groups["conn"].Success;
            var keep = word.StartsWith("screenshot", StringComparison.Ordinal) || word.StartsWith("selfie", StringComparison.Ordinal)
                ? word.TrimEnd('s') + " " : " ";
            return keep;
        });

        s = KindPhraseZh().Replace(s, m =>
        {
            var word = m.Groups["kind"].Value;
            if (!KindWords.TryGetValue(word, out var kinds))
            {
                return m.Value;
            }

            foreach (var k in kinds)
            {
                st.Kinds.Add(k);
            }

            if (word == "pdf")
            {
                st.Extensions.Add("pdf");
                st.Kinds.Clear();
            }

            st.SawNaturalLanguage = true;
            return word is "截图" or "截屏" or "自拍" ? (word == "自拍" ? " selfie " : " screenshot ") : " ";
        });

        return s;
    }

    private static string CleanRemainder(string s)
    {
        s = Whitespace().Replace(s, " ").Trim();
        for (var i = 0; i < 3; i++)
        {
            var before = s;
            s = LeadingConnector().Replace(s, string.Empty).Trim();
            s = TrailingJunk().Replace(s, string.Empty).Trim();
            if (s == before)
            {
                break;
            }
        }

        s = ZhParticlesEdge().Replace(s, string.Empty).Trim();
        return Whitespace().Replace(s, " ").Trim(' ', ',', '.', '?', '!', ':', ';');
    }

    private static List<string> Words(string s)
    {
        var words = new List<string>();
        foreach (Match m in WordToken().Matches(s))
        {
            var w = m.Value.Trim('\'', '-', '.');
            if (w.Length > 0)
            {
                words.Add(w);
            }
        }

        return words;
    }

    // ---------------------------------------------------------------- vocab

    private static readonly Dictionary<string, ItemKind[]> KindWords = new(StringComparer.Ordinal)
    {
        ["image"] = [ItemKind.Image], ["images"] = [ItemKind.Image], ["photo"] = [ItemKind.Image], ["photos"] = [ItemKind.Image],
        ["picture"] = [ItemKind.Image], ["pictures"] = [ItemKind.Image], ["pic"] = [ItemKind.Image], ["pics"] = [ItemKind.Image],
        ["photograph"] = [ItemKind.Image], ["photographs"] = [ItemKind.Image], ["snapshot"] = [ItemKind.Image], ["snapshots"] = [ItemKind.Image],
        ["screenshot"] = [ItemKind.Image], ["screenshots"] = [ItemKind.Image], ["selfie"] = [ItemKind.Image], ["selfies"] = [ItemKind.Image],
        ["img"] = [ItemKind.Image], ["photo-of"] = [ItemKind.Image],
        ["video"] = [ItemKind.Video], ["videos"] = [ItemKind.Video], ["movie"] = [ItemKind.Video], ["movies"] = [ItemKind.Video],
        ["clip"] = [ItemKind.Video], ["clips"] = [ItemKind.Video], ["footage"] = [ItemKind.Video],
        ["audio"] = [ItemKind.Audio], ["song"] = [ItemKind.Audio], ["songs"] = [ItemKind.Audio], ["music"] = [ItemKind.Audio], ["mp3"] = [ItemKind.Audio], ["mp3s"] = [ItemKind.Audio],
        ["pdf"] = [ItemKind.Document], ["pdfs"] = [ItemKind.Document],
        ["document"] = [ItemKind.Document, ItemKind.Spreadsheet, ItemKind.Presentation], ["documents"] = [ItemKind.Document, ItemKind.Spreadsheet, ItemKind.Presentation],
        ["doc"] = [ItemKind.Document], ["docs"] = [ItemKind.Document, ItemKind.Spreadsheet, ItemKind.Presentation],
        ["word"] = [ItemKind.Document], ["docx"] = [ItemKind.Document],
        ["paper"] = [ItemKind.Document], ["papers"] = [ItemKind.Document], ["article"] = [ItemKind.Document], ["articles"] = [ItemKind.Document],
        ["report"] = [ItemKind.Document], ["reports"] = [ItemKind.Document], ["text"] = [ItemKind.Document], ["note"] = [ItemKind.Document], ["notes"] = [ItemKind.Document],
        ["spreadsheet"] = [ItemKind.Spreadsheet], ["spreadsheets"] = [ItemKind.Spreadsheet], ["excel"] = [ItemKind.Spreadsheet], ["sheet"] = [ItemKind.Spreadsheet], ["sheets"] = [ItemKind.Spreadsheet], ["workbook"] = [ItemKind.Spreadsheet], ["workbooks"] = [ItemKind.Spreadsheet], ["xlsx"] = [ItemKind.Spreadsheet],
        ["slide"] = [ItemKind.Presentation], ["slides"] = [ItemKind.Presentation], ["deck"] = [ItemKind.Presentation], ["decks"] = [ItemKind.Presentation],
        ["presentation"] = [ItemKind.Presentation], ["presentations"] = [ItemKind.Presentation], ["powerpoint"] = [ItemKind.Presentation], ["powerpoints"] = [ItemKind.Presentation], ["pptx"] = [ItemKind.Presentation],
        ["code"] = [ItemKind.Code], ["script"] = [ItemKind.Code], ["scripts"] = [ItemKind.Code], ["source"] = [ItemKind.Code],
        ["folder"] = [ItemKind.Folder], ["folders"] = [ItemKind.Folder], ["directory"] = [ItemKind.Folder], ["directories"] = [ItemKind.Folder],
        ["archive"] = [ItemKind.Archive], ["archives"] = [ItemKind.Archive], ["zip"] = [ItemKind.Archive],
        ["email"] = [ItemKind.Email], ["emails"] = [ItemKind.Email], ["program"] = [ItemKind.Executable], ["programs"] = [ItemKind.Executable],
        // Chinese
        ["照片"] = [ItemKind.Image], ["图片"] = [ItemKind.Image], ["相片"] = [ItemKind.Image], ["图像"] = [ItemKind.Image], ["截图"] = [ItemKind.Image],
        ["截屏"] = [ItemKind.Image], ["自拍"] = [ItemKind.Image], ["相册"] = [ItemKind.Image], ["合影"] = [ItemKind.Image], ["合照"] = [ItemKind.Image],
        ["视频"] = [ItemKind.Video], ["录像"] = [ItemKind.Video], ["影片"] = [ItemKind.Video], ["电影"] = [ItemKind.Video],
        ["音乐"] = [ItemKind.Audio], ["歌曲"] = [ItemKind.Audio], ["音频"] = [ItemKind.Audio], ["录音"] = [ItemKind.Audio],
        ["文档"] = [ItemKind.Document, ItemKind.Spreadsheet, ItemKind.Presentation], ["论文"] = [ItemKind.Document], ["文章"] = [ItemKind.Document], ["报告"] = [ItemKind.Document], ["笔记"] = [ItemKind.Document],
        ["表格"] = [ItemKind.Spreadsheet], ["电子表格"] = [ItemKind.Spreadsheet],
        ["幻灯片"] = [ItemKind.Presentation], ["演示文稿"] = [ItemKind.Presentation], ["课件"] = [ItemKind.Presentation],
        ["代码"] = [ItemKind.Code], ["文件夹"] = [ItemKind.Folder], ["压缩包"] = [ItemKind.Archive], ["邮件"] = [ItemKind.Email],
    };

    internal static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "the", "of", "with", "and", "or", "in", "on", "at", "to", "for", "from", "by", "is", "are", "was", "were", "be",
        "that", "this", "these", "those", "some", "any", "all", "my", "me", "i", "it", "its", "which", "where", "who", "whose",
        "there", "has", "have", "having", "showing", "shows", "show", "contains", "containing", "about", "regarding", "related",
        "like", "looks", "look", "one", "file", "files", "please", "find", "search", "into", "onto", "up", "out",
        "的", "了", "在", "和", "与", "是", "有", "一张", "一个", "一些", "关于",
    };

    private sealed class State(string text)
    {
        public string Rest { get; set; } = text;
        public List<string> Terms { get; } = [];
        public List<string> Phrases { get; } = [];
        public List<string> Excluded { get; } = [];
        public HashSet<ItemKind> Kinds { get; } = [];
        public HashSet<string> Extensions { get; } = new(StringComparer.Ordinal);
        public DateRange? Date { get; set; }
        public string? Folder { get; set; }
        public long? MinSize { get; set; }
        public long? MaxSize { get; set; }
        public SortOrder Sort { get; set; }
        public bool SawNaturalLanguage { get; set; }
    }

    // ---------------------------------------------------------------- regexes

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"(?<neg>-)?\b(?<key>ext|extension|type|kind|in|folder|path|after|since|before|until|date|year|on|size|sort):(?<value>""[^""]*""|\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitField();

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex QuotedPhrase();

    [GeneratedRegex(@"(?:^|\s)-([\p{L}\p{N}_.]{2,})")]
    private static partial Regex ExcludedTerm();

    [GeneratedRegex(@"^(?<op>[<>])?\s*(?<n>\d+(?:\.\d+)?)\s*(?<u>kb|mb|gb|k|m|g)?$", RegexOptions.IgnoreCase)]
    private static partial Regex SizeValue();

    [GeneratedRegex(@"^(?:(?:please|pls|hey|ok|okay|can you|could you|would you|will you|help me(?: to)?|i(?:'m| am) looking for|i(?:'m| am) searching for|i need(?: to find)?|i want(?: to (?:find|see))?|find(?: me)?|search(?: for)?|look(?:ing)? for|show(?: me)?|get(?: me)?|give me|locate|bring up|pull up|where(?:'s| is| are| did i (?:put|save))|do i have|are there|is there)\b[\s,]*)+")]
    private static partial Regex LeadingFillerEn();

    [GeneratedRegex(@"^(?:请|麻烦|帮我|帮忙|给我|我想|我要|我需要|找一下|找找|搜一下|搜索|查找|寻找|找|搜|看看|显示|列出|有没有)+\s*")]
    private static partial Regex LeadingFillerZh();

    [GeneratedRegex(@"\b(?<op>larger|bigger|greater|more|over|above|smaller|less|under|below)(?: than)?\s+(?<n>\d+(?:\.\d+)?)\s*(?<u>kb|mb|gb)\b")]
    private static partial Regex SizePhrase();

    [GeneratedRegex(@"\b(?:from |in |during |taken |created |made |modified |edited )*(?<what>today|yesterday|this week|last week|this month|last month|this year|last year|recently|lately)\b")]
    private static partial Regex RelativeDateEn();

    [GeneratedRegex(@"\b(?:from |taken |about )?(?<n>\d{1,2}|a|an|one|two|three|four|five|six|seven|eight|nine|ten|a few|few|a couple of|couple of)\s+(?<u>years?|months?|weeks?|days?)\s+ago\b")]
    private static partial Regex AgoEn();

    [GeneratedRegex(@"\b(?:in |during |from |taken in |of )?(?:(?<last>last)\s+|this\s+)?(?<season>spring|summer|autumn|fall|winter)(?:\s+(?:of\s+)?(?<year>(?:19[7-9]\d|20\d\d)))?\b")]
    private static partial Regex SeasonYearEn();

    [GeneratedRegex(@"\b(?:in |during |from |taken in |of )?(?<month>january|february|march|april|june|july|august|september|october|november|december|jan|feb|mar|apr|jun|jul|aug|sep|sept|oct|nov|dec)\.?(?:\s+(?:of\s+)?(?<year>(?:19[7-9]\d|20\d\d)))\b")]
    private static partial Regex MonthYearEn();

    [GeneratedRegex(@"\b(?:from |between )?(?<y1>(?:19[7-9]\d|20\d\d))\s*(?:-|–|to|and|until)\s*(?<y2>(?:19[7-9]\d|20\d\d))\b")]
    private static partial Regex YearRangeEn();

    [GeneratedRegex(@"\b(?<prep>in|from|during|since|after|before|taken in|of)\s+(?<year>(?:19[7-9]\d|20\d\d))\b")]
    private static partial Regex YearWithPrepositionEn();

    [GeneratedRegex(@"(?<y>(?:19[7-9]\d|20\d\d))年(?:(?<m>\d{1,2})月)?(?:份)?(?:的)?")]
    private static partial Regex ZhYearMonth();

    [GeneratedRegex(@"(?<w>今年|去年|前年|今天|昨天|前天|本周|这周|这个星期|上周|上个星期|这个月|本月|上个月|上月|最近)(?<season>春天|夏天|秋天|冬天|春季|夏季|秋季|冬季)?(?:的)?")]
    private static partial Regex ZhRelative();

    [GeneratedRegex(@"(?<n>\d{1,2}|一|二|两|三|四|五|六|七|八|九|十)(?<u>年|个月|月|天)前(?:的)?")]
    private static partial Regex ZhAgo();

    [GeneratedRegex(@"\b(newest|latest|most recent|recent|oldest|earliest|largest|biggest)\b|(最新|最近的|最早|最大)")]
    private static partial Regex SortWords();

    [GeneratedRegex(@"\b(?:in|inside|under|within|from)\s+(?:the\s+|my\s+)?(?<name>""[^""]+""|'[^']+'|[\p{L}\p{N}_\-. ]{1,40}?)\s+(?:folder|directory|dir)\b|\b(?:folder|directory)\s+(?:named\s+|called\s+)?(?<name>""[^""]+""|\S+)")]
    private static partial Regex FolderPhraseEn();

    [GeneratedRegex(@"(?:在)?(?<name>[\p{L}\p{N}_\-. ]{1,30}?)文件夹(?:里|中|下|里面)?(?:的)?")]
    private static partial Regex FolderPhraseZh();

    [GeneratedRegex(@"(?:\b(?<det>an?|the|some|all|my|any|of)\s+)?\b(?<kind>images?|photos?|pictures?|pics?|photographs?|snapshots?|screenshots?|selfies?|videos?|movies?|clips?|footage|songs?|music|audio|mp3s?|pdfs?|word documents?|word docs?|documents?|docs?|docx|papers?|articles?|reports?|notes|spreadsheets?|excel(?: files?| sheets?)?|sheets|workbooks?|slides?|slide decks?|decks?|presentations?|powerpoints?|folders?|directories|archives?|emails?)\b(?:\s+(?<conn>of|that|which|where|with|showing|containing|depicting|featuring|about|on|regarding|related to|in which|from)\b)?")]
    private static partial Regex KindPhraseEn();

    [GeneratedRegex(@"(?<kind>照片|图片|相片|图像|截图|截屏|自拍|相册|合影|合照|视频|录像|影片|电影|音乐|歌曲|音频|录音|文档|论文|文章|报告|笔记|电子表格|表格|幻灯片|演示文稿|课件|代码|文件夹|压缩包|邮件|pdf)")]
    private static partial Regex KindPhraseZh();

    [GeneratedRegex(@"^(?:of|that|which|where|with|showing|shows|containing|depicting|featuring|about|on|regarding|related to|in which|from|is|are|has|have|having|there is|there are|me|my|the|some|any|all|for)\b\s*")]
    private static partial Regex LeadingConnector();

    [GeneratedRegex(@"\s*\b(?:please|thanks|thank you|for me|i took|i have|i saved|i made|on my (?:pc|computer|laptop|disk|drive))\b\s*$")]
    private static partial Regex TrailingJunk();

    [GeneratedRegex(@"^(?:的|一张|一个|一些|有|关于)+|(?:的|吧|呢|啊)+$")]
    private static partial Regex ZhParticlesEdge();

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}'_\-.]*")]
    private static partial Regex WordToken();

    [GeneratedRegex(@"^[\p{L}\p{N}_\-]+\.[a-z0-9]{1,5}$|^[a-z]*\d+[a-z\d_\-]*$|[_\\/]")]
    private static partial Regex FilenameLike();

    [GeneratedRegex(@"\b(?:without|not|no|except|excluding|but not|none)\b|不是|没有|除了|不要")]
    private static partial Regex NegationOrComplex();
}
