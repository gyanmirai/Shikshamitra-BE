# Portable PDF fonts

Noto Sans Gujarati supplies Gujarati glyphs, and Noto Sans Devanagari supplies Devanagari glyphs without relying on fonts installed on the API host.
The application embeds and registers these fonts once; Latin text continues to use QuestPDF's bundled Lato family.
Missing-font and missing-glyph validation remains enabled.
The shared PDF page styles select Lato, then Noto Sans Gujarati and Noto Sans Devanagari as fallbacks.
Font registration alone does not select a fallback, so existing report and appraisal generators use the same style extension.
Custom document font choices retain their priority before these fallback families.
Employee and student cards keep their existing SVG renderer.
When a card's chosen font is not installed on the API host, English and Gujarati letters use Public Sans, and Devanagari letters use Noto Sans Devanagari.
One card field can mix the scripts.

The font is from [Google Fonts Noto Sans Gujarati](https://github.com/google/fonts/tree/main/ofl/notosansgujarati).
The original filename is `NotoSansGujarati[wdth,wght].ttf`.
Its SHA256 is `9901D8552F1DD5D2C50DBD4CAA6F6E174E74E8264F06594AB259AE6E7B1AC428`.
The unchanged SIL Open Font License is included in `OFL-NotoSansGujarati.txt` and copied with application build/publish output.

The Devanagari Regular and Bold files are copied unchanged from `Shikshamitra-FE/public/fonts/` in the wrapper workspace.
Their unchanged SIL Open Font License is included in `NotoSansDevanagari-OFL.txt` and copied with application build/publish output.

| Font file | SHA256 |
|---|---|
| `NotoSansDevanagari-Regular.ttf` | `6600A318C94F6C7D5D6EA6E0133C017748C6449F426558ADB9691747D2165613` |
| `NotoSansDevanagari-Bold.ttf` | `68AD1DC7AED6FF8D8EA32414AACA0039C47DAD57F019E9A108ADC0F63386B991` |

The Public Sans Regular and Bold files are unchanged copies of `ShikshaMitraUnicode-Regular.ttf` and `ShikshaMitraUnicode-Bold.ttf` from `Shikshamitra-FE/public/fonts/`.
They combine Public Sans with Gujarati glyphs.
Their unchanged SIL Open Font License is included in `PublicSans-OFL.txt` and copied with application build/publish output.

| Font file | SHA256 |
|---|---|
| `PublicSans-Regular.ttf` | `FEB65E636381C178884D2A8E47BDA933F41186E3196D45ABF852AF2FEFD48E33` |
| `PublicSans-Bold.ttf` | `E9F68A4F0208944C1A3EEC30C01C7ECFBEEB8DBBD2DBBCC3D56889E17ED52050` |

Font embedding does not certify PDF accessibility or statutory wage-slip applicability.
