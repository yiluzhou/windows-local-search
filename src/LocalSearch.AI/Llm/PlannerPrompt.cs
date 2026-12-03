using System.Globalization;
using System.Text;

namespace LocalSearch.AI.Llm;

/// <summary>Chat-template families. Templates are rendered by hand because the built-in template
/// matcher cannot express enable_thinking=false.</summary>
public enum TemplateFamily
{
    Qwen35,
    MiniCpm,
}

/// <summary>System prompt (with C#-computed date anchors), chat templates and output grammar for the planner.</summary>
public static class PlannerPrompt
{
    /// <summary>Prefix = everything up to (and including) the start of the user turn. It is evaluated once
    /// and its KV/recurrent state reused for every query.</summary>
    public static string Prefix(TemplateFamily f, string system) => f switch
    {
        TemplateFamily.Qwen35 or TemplateFamily.MiniCpm =>
            $"<|im_start|>system\n{system}<|im_end|>\n<|im_start|>user\n",
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };

    /// <summary>Suffix = user query + end of turn + assistant header with an empty (closed) think block,
    /// which is how each family's template renders enable_thinking=false.</summary>
    public static string Suffix(TemplateFamily f, string query) => f switch
    {
        TemplateFamily.Qwen35 or TemplateFamily.MiniCpm => $"{query}<|im_end|>\n<|im_start|>assistant\n<think>\n\n</think>\n\n",
        _ => throw new ArgumentOutOfRangeException(nameof(f)),
    };

    public static string SystemPrompt(DateOnly today)
    {
        static string D(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var y = today.Year;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var lastMonthStart = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
        var lastMonthEnd = new DateOnly(today.Year, today.Month, 1).AddDays(-1);

        // Most recent completed season (meteorological, northern hemisphere).
        (DateOnly, DateOnly) LastSeason(int startMonth)
        {
            for (var year = y; year > y - 2; year--)
            {
                var s = new DateOnly(year, startMonth, 1);
                var e = s.AddMonths(3).AddDays(-1);
                if (e < today) return (s, e);
            }
            throw new InvalidOperationException();
        }
        var (spS, spE) = LastSeason(3);
        var (suS, suE) = LastSeason(6);
        var (auS, auE) = LastSeason(9);
        var (wiS, wiE) = LastSeason(12);

        var sb = new StringBuilder();
        sb.Append($$"""
You turn a person's file-search request into a JSON search plan for a desktop file search engine. Reply with the JSON object only.

Today is {{D(today)}} ({{today.DayOfWeek}}).
Date reference (copy these exact ranges):
- yesterday / 昨天: {{D(today.AddDays(-1))}} to {{D(today.AddDays(-1))}}
- day before yesterday / 前天: {{D(today.AddDays(-2))}} to {{D(today.AddDays(-2))}}
- this week / 本周 / 这周: {{D(monday)}} to {{D(today)}}
- last week / 上周: {{D(monday.AddDays(-7))}} to {{D(monday.AddDays(-1))}}
- this month / 本月 / 这个月: {{D(new DateOnly(y, today.Month, 1))}} to {{D(today)}}
- last month / 上个月: {{D(lastMonthStart)}} to {{D(lastMonthEnd)}}
- this year / 今年: {{y}}-01-01 to {{D(today)}}
- last year / 去年: {{y - 1}}-01-01 to {{y - 1}}-12-31
- two years ago / 前年: {{y - 2}}-01-01 to {{y - 2}}-12-31
- three years ago / 三年前 / 大前年: {{y - 3}}-01-01 to {{y - 3}}-12-31
- last spring: {{D(spS)}} to {{D(spE)}}; last summer: {{D(suS)}} to {{D(suE)}}; last autumn/fall: {{D(auS)}} to {{D(auE)}}; last winter: {{D(wiS)}} to {{D(wiE)}}
- "去年夏天" / "summer of last year": {{y - 1}}-06-01 to {{y - 1}}-08-31 (other seasons of a given year: spring 03-01..05-31, autumn 09-01..11-30)
- a year such as "2021年" or "in 2021": 2021-01-01 to 2021-12-31; "from 2019 to 2021": 2019-01-01 to 2021-12-31
- "before 2020": date_from "" and date_to 2019-12-31; "since/after <date>": date_from = that date, date_to ""
- a month name without a year means its most recent occurrence that is not in the future
- "past N days/weeks/months": today minus N to {{D(today)}}
- no time mentioned: both dates ""

Fields:
- intent: "image" for photos, pictures, images, screenshots, selfies, scans, posters (图片, 照片, 相片, 截图, 扫描件, 合影, 全家福); "video" for videos, clips, movies (视频, 录像); "audio" for recordings, music, podcasts, voice memos (音频, 录音); "code" for source code, scripts, config files; "document" for PDFs, Word/Excel/PowerPoint files, papers, reports, invoices, contracts, resumes, notes, statements, letters (文档, 文件, 论文, 报告, 发票, 合同, 简历); "any" when unclear.
- semantic: a short English description of what the file shows or is about, as a caption (translate Chinese into English). Remove request words ("help me find", "show me", "photos of", "a picture of", "帮我找", "的照片"), dates, folder names, file formats and sorting words. "" if nothing is left.
- keywords: only exact proper nouns (names of people, companies, places, landmarks, products) and quoted text or file names, kept in the user's original language and script. Never generic words. Usually [].
- file_types: lowercase file extensions, only when the user names a format or an application: PDF->pdf, Word->docx, Excel/spreadsheet->xlsx, PowerPoint/PPT/slides/presentation->pptx, PNG->png, JPG->jpg, MP3->mp3, MP4->mp4, Python->py, JSON->json. Otherwise [].
- folder_hint: a folder name the user mentions (e.g. "Downloads", "下载", "Pictures"), else "".
- sort: "newest" for newest/latest/most recent/最新/最近; "oldest" for oldest/earliest/最早; "largest" for biggest/largest/最大; otherwise "relevance".

Examples:
Request: 帮我找去年在杭州西湖拍的日落照片
{"intent":"image","semantic":"sunset over a lake","keywords":["杭州西湖"],"file_types":[],"date_from":"{{y - 1}}-01-01","date_to":"{{y - 1}}-12-31","folder_hint":"","sort":"relevance"}
Request: latest quarterly report spreadsheets from Henderson Ltd in my Documents folder
{"intent":"document","semantic":"quarterly report","keywords":["Henderson Ltd"],"file_types":["xlsx"],"date_from":"","date_to":"","folder_hint":"Documents","sort":"newest"}
Request: show me a photo of an old man fishing from a small boat
{"intent":"image","semantic":"an old man fishing from a small boat","keywords":[],"file_types":[],"date_from":"","date_to":"","folder_hint":"","sort":"relevance"}
""");
        return sb.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>GBNF for the flat plan. Fixed key order, bounded string/array lengths, single optional spaces
    /// only (prevents whitespace/newline runaway that small models fall into under grammar constraints).</summary>
    public const string Gbnf = """
root ::= "{" "\"intent\":" ws intent "," ws "\"semantic\":" ws str "," ws "\"keywords\":" ws strarr "," ws "\"file_types\":" ws extarr "," ws "\"date_from\":" ws date "," ws "\"date_to\":" ws date "," ws "\"folder_hint\":" ws str "," ws "\"sort\":" ws sort "}"
intent ::= "\"image\"" | "\"document\"" | "\"video\"" | "\"audio\"" | "\"code\"" | "\"any\""
sort ::= "\"relevance\"" | "\"newest\"" | "\"oldest\"" | "\"largest\""
str ::= "\"" chr{0,160} "\""
chr ::= [^"\\\x00-\x1F] | "\\" ["\\/nt]
strarr ::= "[" ( str ( "," ws str ){0,7} )? "]"
ext ::= "\"" [a-z0-9]{1,5} "\""
extarr ::= "[" ( ext ( "," ws ext ){0,9} )? "]"
date ::= "\"\"" | "\"" [12] [0-9] [0-9] [0-9] "-" [01] [0-9] "-" [0-3] [0-9] "\""
ws ::= " "?
""";
}
