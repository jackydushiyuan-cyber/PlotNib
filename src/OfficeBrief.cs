// Pure parameter model for the five-sheet demo. No AutoCAD or JSON package dependency.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PlotNib {
    public sealed class OfficeBrief {
        public const string Format = "plotnib/office-brief/1";
        public const string ConceptFormat = "plotnib/office-brief/2";
        public const int MaxBytes = 32768;
        public readonly int WindowWidth, FloorHeight, LobbySetback;
        // Entry is a displacement in whole bays relative to the centre line.
        public readonly int Entry, Canopy;
        public readonly bool HasConcept, Paired;
        // These are user-selected references, never evidence of verification or permission.
        public readonly string SourceSha256;
        public readonly string[] Entries;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly Regex EntryId = new Regex(@"\A[A-Za-z][A-Za-z0-9_-]{0,79}\z");
        static readonly Regex Sha = new Regex(@"\A[0-9a-f]{64}\z");
        static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.Ordinal) {
            "prototype", "constructor", "hasOwnProperty", "isPrototypeOf",
            "propertyIsEnumerable", "toLocaleString", "toString", "valueOf"
        };

        static void Require(bool ok) {
            if (!ok) throw new InvalidDataException("办公楼参数不符合示例格式或可选范围。请重新导出参数文件。");
        }

        static void Validate(int w, int h, int s, string sha, string[] entries) {
            Require(w >= 1500 && w <= 2100 && w % 100 == 0 &&
                    (h == 3360 || h == 3600 || h == 3840) &&
                    s >= 900 && s <= 1800 && s % 100 == 0);
            Require(entries != null && entries.Length <= 32 &&
                    (sha == null ? entries.Length == 0 : Sha.IsMatch(sha)));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in entries)
                Require(id != null && EntryId.IsMatch(id) && !Reserved.Contains(id) && seen.Add(id));
        }

        OfficeBrief(int width, int height, int setback, string sha, string[] entries,
                    bool concept, int entry, int canopy, bool paired) {
            Validate(width, height, setback, sha, entries);
            Require(entry >= -1 && entry <= 1 && (canopy == 2900 || canopy == 4200));
            Require(concept || (entry == 0 && canopy == 2900 && !paired));
            WindowWidth = width;
            FloorHeight = height;
            LobbySetback = setback;
            SourceSha256 = sha;
            Entries = (string[])entries.Clone();
            HasConcept = concept;
            Entry = entry;
            Canopy = canopy;
            Paired = paired;
        }

        public static OfficeBrief Create(int width, int height, int setback) {
            return new OfficeBrief(width, height, setback, null, new string[0], false, 0, 2900, false);
        }

        public static OfficeBrief Create(int width, int height, int setback, int entry, int canopy, bool paired) {
            return new OfficeBrief(width, height, setback, null, new string[0], true, entry, canopy, paired);
        }

        public static OfficeBrief Read(byte[] utf8) {
            Require(utf8 != null && utf8.Length > 0 && utf8.Length <= MaxBytes);
            string text;
            try { text = Utf8.GetString(utf8); }
            catch (DecoderFallbackException) { throw new InvalidDataException("请使用 UTF-8 编码的办公楼参数 JSON。"); }
            return new Reader(text).Parse();
        }

        public byte[] Bytes() {
            // Validate the public array copy on every export before interpolating its ASCII IDs.
            var ids = (string[])Entries.Clone();
            Validate(WindowWidth, FloorHeight, LobbySetback, SourceSha256, ids);
            string content = "{\"format\":\"" + (HasConcept ? ConceptFormat : Format) + "\",\"windowWidth\":" +
                WindowWidth.ToString(CultureInfo.InvariantCulture) + ",\"floorHeight\":" +
                FloorHeight.ToString(CultureInfo.InvariantCulture) + ",\"lobbySetback\":" +
                LobbySetback.ToString(CultureInfo.InvariantCulture) + ",\"sourceSha256\":" +
                (SourceSha256 == null ? "null" : "\"" + SourceSha256 + "\"") +
                ",\"entries\":[" + (ids.Length == 0 ? "" : "\"" + String.Join("\",\"", ids) + "\"") + "]";
            if (HasConcept)
                content += ",\"entry\":" + Entry.ToString(CultureInfo.InvariantCulture) +
                    ",\"canopy\":" + Canopy.ToString(CultureInfo.InvariantCulture) +
                    ",\"paired\":" + (Paired ? "true" : "false");
            return Utf8.GetBytes(content + "}");
        }

        // Deliberately narrow JSON grammar. General object deserializers can ignore
        // unknown fields, coerce numeric strings, or silently keep repeated keys.
        sealed class Reader {
            readonly string text;
            int at;
            internal Reader(string value) {
                text = value;
                if (value.Length > 0 && value[0] == '\ufeff') at = 1;
            }
            void Space() {
                while (at < text.Length && " \t\r\n".IndexOf(text[at]) >= 0) at++;
            }
            bool Take(char c) {
                Space();
                if (at >= text.Length || text[at] != c) return false;
                at++;
                return true;
            }
            string Token() {
                Require(Take('"'));
                var result = new StringBuilder();
                while (at < text.Length) {
                    char c = text[at++];
                    if (c == '"') return result.ToString();
                    if (c == '\\') {
                        Require(at < text.Length);
                        c = text[at++];
                        if (c == 'u') {
                            int code = 0;
                            for (int j = 0; j < 4; j++) {
                                Require(at < text.Length);
                                int digit = "0123456789abcdefABCDEF".IndexOf(text[at++]);
                                Require(digit >= 0);
                                code = code * 16 + (digit >= 16 ? digit - 6 : digit);
                            }
                            c = (char)code;
                        } else Require(c == '/' || c == '"' || c == '\\');
                    }
                    Require(c >= 32 && c <= 126 && result.Length < 80);
                    result.Append(c);
                }
                throw new InvalidDataException("参数字符串未结束。");
            }
            int Integer() {
                Space();
                Require(at < text.Length && text[at] >= '1' && text[at] <= '9');
                int number = 0;
                while (at < text.Length && text[at] >= '0' && text[at] <= '9') {
                    number = number * 10 + (text[at++] - '0');
                    Require(number <= 9999);
                }
                return number;
            }
            bool Literal(string value) {
                Space();
                if (at + value.Length > text.Length ||
                    String.CompareOrdinal(text, at, value, 0, value.Length) != 0) return false;
                at += value.Length;
                return true;
            }
            int EntryOffset() {
                if (Literal("-1")) return -1;
                if (Literal("0")) return 0;
                Require(Literal("1"));
                return 1;
            }
            string[] EntryList() {
                Require(Take('['));
                var items = new List<string>();
                if (!Take(']')) {
                    do {
                        Require(items.Count < 32);
                        items.Add(Token());
                    } while (Take(','));
                    Require(Take(']'));
                }
                return items.ToArray();
            }
            internal OfficeBrief Parse() {
                int w = 0, h = 0, s = 0, entry = 0, canopy = 2900;
                bool paired = false;
                string sha = null, format = null;
                string[] entries = null;
                var seen = new HashSet<string>(StringComparer.Ordinal);
                Require(Take('{'));
                do {
                    string key = Token();
                    Require(seen.Add(key) && Take(':'));
                    switch (key) {
                        case "format": format = Token(); break;
                        case "windowWidth": w = Integer(); break;
                        case "floorHeight": h = Integer(); break;
                        case "lobbySetback": s = Integer(); break;
                        case "sourceSha256": sha = Literal("null") ? null : Token(); break;
                        case "entries": entries = EntryList(); break;
                        case "entry": entry = EntryOffset(); break;
                        case "canopy": canopy = Integer(); break;
                        case "paired":
                            paired = Literal("true");
                            Require(paired || Literal("false"));
                            break;
                        default: throw new InvalidDataException("参数文件含未支持的字段。");
                    }
                } while (Take(','));
                // Never accept a v2 field in place of a missing v1 field.
                bool concept = format == ConceptFormat;
                Require(concept ? seen.Count == 9 :
                    format == Format && seen.Count == 6 && !seen.Contains("entry") &&
                    !seen.Contains("canopy") && !seen.Contains("paired"));
                Require(Take('}'));
                Space();
                Require(at == text.Length);
                return new OfficeBrief(w, h, s, sha, entries, concept, entry, canopy, paired);
            }
        }
    }
}
