namespace CoreIdml.Cli.Tools;

/// <summary>
/// The JSON Schema of a document spec (CoreIdml.Json.DocumentSpec, read by IdmlJson.CreateDocument and Apply), for the
/// input schemas of idml_create and idml_apply: every field, its unit and its allowed values, so a client can write a
/// spec without the source. Kept in step with SpecModel.cs and SpecChecker.cs (CliAndMcpTests checks the field names).
/// </summary>
internal static class SpecSchema
{
    /// <summary>The "spec" property, referring to <see cref="Definitions"/>.</summary>
    public const string Property = """ "spec":{"$ref":"#/$defs/spec"}""";

    /// <summary>
    /// The "$defs" member to add to the root of the input schema, on one line: MCP over stdio sends one message per
    /// line, so a schema must not contain a line break.
    /// </summary>
    public static readonly string Definitions = Compact(Source);

    private const string Source = """
        "$defs":{
        "spec":{"type":"object","description":"Declare colours and styles before anything uses them (or they must exist already, for idml_apply).","properties":{
          "unit":{"type":"string","enum":["pt","mm","cm","in"],"description":"For positions, sizes, margins, bleed, gutters, insets, corner radii, table sizes. Default pt. Font size, leading, spacing, indents, stroke weights: always pt."},
          "page":{"type":"object","description":"idml_create only","properties":{
            "size":{"type":"string","enum":["A4","A3","A5","Letter","Legal"],"description":"Default A4; ignored when width and height are given"},
            "width":{"type":"number"},"height":{"type":"number"},"landscape":{"type":"boolean"},
            "margins":{"$ref":"#/$defs/spacing","description":"Default 36 pt"},
            "facingPages":{"type":"boolean"},
            "columns":{"type":"integer","minimum":1},"columnGutter":{"type":"number"},
            "bleed":{"type":"number"},
            "baselineGrid":{"type":"object","required":["increment"],"description":"The document baseline grid, for paragraphs with alignToBaselineGrid","properties":{
              "start":{"type":"number","description":"First grid line, in unit from the top of the page (or top margin). Default 36 pt"},
              "increment":{"type":"number","exclusiveMinimum":0,"description":"pt between lines: the body leading"},
              "relativeTo":{"type":"string","enum":["page","topMargin"],"description":"Default page"}}}}},
          "colors":{"type":"array","description":"Black, Paper, Registration, None always exist","items":{"type":"object","required":["name"],"properties":{
            "name":{"type":"string"},
            "cmyk":{"type":"array","items":{"type":"number","minimum":0,"maximum":100},"minItems":4,"maxItems":4},
            "rgb":{"type":"array","items":{"type":"number","minimum":0,"maximum":255},"minItems":3,"maxItems":3},
            "hex":{"type":"string","pattern":"^#[0-9A-Fa-f]{6}$"},
            "lab":{"type":"array","items":{"type":"number","minimum":-128,"maximum":127},"minItems":3,"maxItems":3,"description":"L 0-100, a and b -128 to 127"},
            "spot":{"type":"boolean","description":"A spot colour: its own ink and plate (a PDF Separation), the values its alternate. Default false (process)"}}}},
          "gradients":{"type":"array","description":"Gradient swatches, after colors: use the name as fill, stroke or text color","items":{"type":"object","required":["name","stops"],"properties":{
            "name":{"type":"string"},"type":{"type":"string","enum":["linear","radial"],"description":"Default linear"},
            "stops":{"type":"array","minItems":2,"items":{"type":"object","required":["color"],"properties":{
              "color":{"type":"string","description":"Colour swatch"},"location":{"type":"number","minimum":0,"maximum":100,"description":"Percent; default evenly spaced"},
              "midpoint":{"type":"number","minimum":13,"maximum":87,"description":"Where it mixes half and half with the stop before, percent; default 50"}}}}}}},
          "objectStyles":{"type":"array","description":"Looks shared by frames and shapes (cards, captions, sidebars), applied with objectStyle on items","items":{"type":"object","required":["name"],"properties":{
            "name":{"type":"string"},"basedOn":{"type":"string","description":"Object style declared before"},
            "fill":{"type":"string"},"fillTint":{"type":"number","minimum":0,"maximum":100},"stroke":{"type":"string"},"strokeWeight":{"type":"number","minimum":0},
            "strokeTint":{"type":"number","minimum":0,"maximum":100},"strokeType":{"type":"string","enum":["solid","dashed","dotted"]},
            "cornerRadius":{"type":"number","minimum":0},"opacity":{"type":"number","minimum":0,"maximum":100},
            "columns":{"type":"integer","minimum":1,"description":"Text frames"},"columnGutter":{"type":"number"},"inset":{"$ref":"#/$defs/spacing"},
            "verticalAlign":{"type":"string","enum":["top","center","bottom","justify"]}}}},
          "characterStyles":{"type":"array","items":{"$ref":"#/$defs/style"}},
          "paragraphStyles":{"type":"array","items":{"$ref":"#/$defs/style"}},
          "conditions":{"type":"array","description":"Conditional text conditions, used by paragraphs[].conditions and runs[].conditions. Text whose conditions are all hidden is kept but not shown or exported","items":{"type":"object","required":["name"],"properties":{
            "name":{"type":"string","description":"No spaces"},"visible":{"type":"boolean","description":"Default true"},
            "indicator":{"type":"string","enum":["highlight","underline"],"description":"On screen only"},"indicatorColor":{"type":"string","description":"UI colour: LightBlue, Red, Green, Blue, Gray, ..."},
            "underlineStyle":{"type":"string","enum":["solid","wavy","dashed"]}}}},
          "masters":{"type":"array","description":"Master pages: headers, rules, folios drawn once and shown on every page applying them. Built after styles, before pages. A master fills the document's master of the same name or prefix (renaming it); a name without a prefix gets the next free letter, and in idml_create the first one fills the default A-Master, which every page applies","items":{"type":"object","required":["name"],"properties":{
            "name":{"type":"string","description":"Prefix-Name, e.g. B-Chapter (prefix 1-4 characters), or a name alone"},
            "basedOn":{"type":"string","description":"Master declared before (or in the document) whose items show behind this one's"},
            "margins":{"$ref":"#/$defs/spacing"},
            "items":{"type":"array","description":"On every page of the master (both pages with facingPages); page coordinates","items":{"$ref":"#/$defs/item"}},
            "left":{"type":"array","description":"Left page only (facingPages)","items":{"$ref":"#/$defs/item"}},
            "right":{"type":"array","description":"Right page only (facingPages)","items":{"$ref":"#/$defs/item"}}}}},
          "pages":{"type":"array","items":{"type":"object","properties":{
            "index":{"type":"integer","minimum":0,"description":"Draw on this existing page. Without it, idml_create uses the next page and idml_apply appends one."},
            "margins":{"$ref":"#/$defs/spacing"},
            "master":{"type":"string","description":"Master name or prefix, or none. Default the first master"},
            "items":{"type":"array","items":{"$ref":"#/$defs/item"}}}}},
          "bookmarks":{"type":"array","description":"The PDF outline: titles going to a page or a run's anchor, made after the pages","items":{"$ref":"#/$defs/bookmark"}}}},
        "spacing":{"type":"object","description":"Sides fall back to all, then 0","properties":{"all":{"type":"number"},"top":{"type":"number"},"right":{"type":"number"},"bottom":{"type":"number"},"left":{"type":"number"}}},
        "style":{"allOf":[{"$ref":"#/$defs/format"}],"type":"object","required":["name"],"properties":{"name":{"type":"string"},"basedOn":{"type":"string","description":"Declared before this one"}},"description":"Updated when the name exists"},
        "format":{"type":"object","description":"Runs and character styles take only the character fields: font, fontStyle, size, color, tint, underline, strikeThrough, tracking, caps, position, stroke, strokeWeight, strokeTint, skew, noBreak and the underline and strikeThrough options. For lists, prefer a paragraph style with list set.","properties":{
          "font":{"type":"string","description":"Installed family (idml_list_fonts), e.g. Arial"},
          "fontStyle":{"type":"string","description":"e.g. Regular, Bold, Bold Italic"},
          "size":{"type":"number"},"leading":{"type":"number"},
          "color":{"type":"string","description":"Swatch"},"tint":{"type":"number","minimum":0,"maximum":100},
          "align":{"type":"string","enum":["left","center","right","justify","justifyAll"],"description":"justify: last line left"},
          "spaceBefore":{"type":"number"},"spaceAfter":{"type":"number"},
          "firstLineIndent":{"type":"number"},"leftIndent":{"type":"number"},"rightIndent":{"type":"number"},
          "underline":{"type":"boolean"},"strikeThrough":{"type":"boolean"},
          "tracking":{"type":"number","description":"1/1000 em"},
          "caps":{"type":"string","enum":["normal","allCaps","smallCaps","capToSmallCap"]},
          "position":{"type":"string","enum":["normal","superscript","subscript"]},
          "stroke":{"type":"string","description":"Text outline swatch; None removes"},"strokeWeight":{"type":"number","minimum":0,"description":"Text outline pt"},"strokeTint":{"type":"number","minimum":0,"maximum":100},
          "skew":{"type":"number","minimum":-85,"maximum":85,"description":"False italic, degrees; positive leans right"},
          "noBreak":{"type":"boolean","description":"No Break: the line never breaks inside this text (a name, a number with its unit)"},
          "underlineWeight":{"type":"number","minimum":0,"description":"pt, with underline true"},"underlineOffset":{"type":"number","description":"pt below the baseline"},
          "underlineColor":{"type":"string","description":"Swatch; default the text colour"},"underlineTint":{"type":"number","minimum":0,"maximum":100},
          "underlineType":{"type":"string","enum":["solid","dashed","dotted","wavy","thickThin"]},
          "strikeThroughWeight":{"type":"number","minimum":0,"description":"pt, with strikeThrough true"},"strikeThroughOffset":{"type":"number","description":"pt above the baseline"},
          "strikeThroughColor":{"type":"string","description":"Swatch; default the text colour"},"strikeThroughTint":{"type":"number","minimum":0,"maximum":100},
          "strikeThroughType":{"type":"string","enum":["solid","dashed","dotted","wavy","thickThin"]},
          "list":{"type":"string","enum":["bullet","numbered","none"],"description":"Paragraphs and paragraph styles. InDesign draws the bullet or number: do not type it in the text. Hanging list: leftIndent 18, firstLineIndent -18 (the tab after the marker stops at the left indent)."},
          "bullet":{"type":"string","description":"One character; default •"},
          "bulletAfter":{"type":"string","description":"After the bullet; default a tab. ^m em space, ^> en space"},
          "numberFormat":{"type":"string","enum":["1","01","001","0001","a","A","i","I"],"description":"Default 1"},
          "numberText":{"type":"string","description":"^# the number, ^1-^9 that level's number, \\t a tab. Default ^#.\\t; e.g. ^#)\\t or ^1.^#\\t"},
          "listLevel":{"type":"integer","minimum":1,"maximum":9,"description":"Restarts after any paragraph of a higher level"},
          "startAt":{"type":"integer","description":"Paragraph: restart numbering at this number. Style: first number"},
          "tabs":{"type":"array","description":"Paragraphs and paragraph styles: tab stops, replacing the style's; [] clears them (default stops every 36 pt). Put \\t in the text. Table of contents: [{\"position\":400,\"align\":\"right\",\"leader\":\".\"}]","items":{"$ref":"#/$defs/tab"}},
          "keepWithNext":{"type":"integer","minimum":0,"maximum":5,"description":"Paragraphs and paragraph styles: keep the last line with the next paragraph's first N lines. Headings: 1"},
          "keepTogether":{"type":"boolean","description":"Never break the paragraph across columns or frames"},
          "keepFirstLines":{"type":"integer","minimum":1,"maximum":50,"description":"Lines kept before a column break (orphans); InDesign's default 2"},
          "keepLastLines":{"type":"integer","minimum":1,"maximum":50,"description":"Lines kept after a column break (widows); InDesign's default 2"},
          "startParagraph":{"type":"string","enum":["anywhere","nextColumn","nextFrame","nextPage","nextOddPage","nextEvenPage"],"description":"Where the paragraph starts: chapter openers on nextPage or nextOddPage (the story's frames decide where that is)"},
          "dropCapLines":{"type":"integer","minimum":0,"maximum":25,"description":"Paragraphs and paragraph styles: drop cap this many lines deep (0 removes it)"},
          "dropCapCharacters":{"type":"integer","minimum":0,"maximum":150,"description":"Default 1"},
          "dropCapStyle":{"type":"string","description":"Character style of the drop cap (colour, font)"},
          "nestedStyles":{"type":"array","description":"Character styles in sequence from the paragraph start, e.g. a bold lead-in: [{\"style\":\"Lead\",\"through\":\"words\",\"count\":3}] or [{\"style\":\"Term\",\"upTo\":\":\"}]. [] clears","items":{"$ref":"#/$defs/nestedStyle"}},
          "grepStyles":{"type":"array","description":"Character styles on the text an expression matches, later ones winning: [{\"style\":\"Number\",\"expression\":\"\\\\d+\"}]. [] clears","items":{"$ref":"#/$defs/grepStyle"}},
          "alignToBaselineGrid":{"type":"boolean","description":"Baselines on the document grid (page.baselineGrid)"},
          "gridFirstLineOnly":{"type":"boolean","description":"Only the first line snaps to the grid"},
          "spanColumns":{"type":"integer","minimum":0,"maximum":40,"description":"Headline across the frame's columns: 0 all, N the first N, 1 back to one column"},
          "splitColumns":{"type":"integer","minimum":1,"maximum":40,"description":"Split the paragraph's column into N sub-columns (1: none)"},
          "splitGutter":{"type":"number","minimum":0,"description":"pt between split sub-columns; default 6"},
          "ruleAbove":{"type":"boolean","description":"Paragraphs and paragraph styles: a rule above (the ruleAbove fields turn it on too; false removes)"},
          "ruleAboveColor":{"type":"string","description":"Swatch; default the text colour"},"ruleAboveWeight":{"type":"number","minimum":0,"description":"pt"},
          "ruleAboveOffset":{"type":"number","description":"pt up from the first baseline"},"ruleAboveTint":{"type":"number","minimum":0,"maximum":100},
          "ruleAboveType":{"type":"string","enum":["solid","dashed","dotted","wavy","thickThin"]},"ruleAboveWidth":{"type":"string","enum":["column","text"]},
          "ruleAboveLeftIndent":{"type":"number"},"ruleAboveRightIndent":{"type":"number"},
          "ruleBelow":{"type":"boolean","description":"A rule below (the ruleBelow fields turn it on too; false removes)"},
          "ruleBelowColor":{"type":"string"},"ruleBelowWeight":{"type":"number","minimum":0},
          "ruleBelowOffset":{"type":"number","description":"pt down from the last baseline"},"ruleBelowTint":{"type":"number","minimum":0,"maximum":100},
          "ruleBelowType":{"type":"string","enum":["solid","dashed","dotted","wavy","thickThin"]},"ruleBelowWidth":{"type":"string","enum":["column","text"]},
          "ruleBelowLeftIndent":{"type":"number"},"ruleBelowRightIndent":{"type":"number"},
          "border":{"type":"string","description":"A box round the paragraph: swatch; None removes"},"borderWeight":{"type":"number","minimum":0,"description":"pt, every side"},
          "borderTint":{"type":"number","minimum":0,"maximum":100},"borderType":{"type":"string","enum":["solid","dashed","dotted","wavy","thickThin"]},
          "borderOffset":{"$ref":"#/$defs/spacing","description":"pt between text and border"},"borderCornerRadius":{"type":"number","minimum":0},
          "shading":{"type":"string","description":"Background of the paragraph: swatch; None removes"},"shadingTint":{"type":"number","minimum":0,"maximum":100,"description":"InDesign's default is 20: give 100 for the full colour"},
          "shadingOffset":{"$ref":"#/$defs/spacing","description":"pt the shading reaches beyond the text"},"shadingCornerRadius":{"type":"number","minimum":0}}},
        "nestedStyle":{"type":"object","required":["style"],"description":"through or upTo, not both","properties":{
          "style":{"type":"string","description":"Character style"},
          "through":{"type":"string","description":"Ends after the delimiter: words, characters, sentences, letters, digits, tabs, lineBreak, endNestedStyle, or one character"},
          "upTo":{"type":"string","description":"Ends before the delimiter (same values)"},
          "count":{"type":"integer","minimum":1,"description":"Default 1"}}},
        "grepStyle":{"type":"object","required":["style","expression"],"properties":{
          "style":{"type":"string","description":"Character style"},
          "expression":{"type":"string","description":"InDesign GREP, e.g. \\d+"}}},
        "tab":{"type":"object","required":["position"],"properties":{
          "position":{"type":"number","minimum":0,"description":"pt from the frame's left edge, inside its inset"},
          "align":{"type":"string","enum":["left","center","right","decimal"],"description":"Default left. decimal: alignOn sits on the stop; text without it ends there"},
          "leader":{"type":"string","maxLength":8,"description":"Repeated across the tab's space: . - _ ·"},
          "alignOn":{"type":"string","description":"decimal: the character, default ."}}},
        "item":{"type":"object","description":"x/y: top-left corner from the page's top-left, y down, margins not added.","properties":{
          "type":{"type":"string","enum":["text","table","image","rectangle","ellipse","line"],"description":"Default text"},
          "name":{"type":"string","description":"idml_fill, continueFrom and reports find frames by it"},
          "label":{"type":"string","description":"Script label"},"tag":{"type":"string","description":"XML tag to bind"},
          "layer":{"type":"string","description":"Created if missing"},
          "x":{"type":"number"},"y":{"type":"number"},"width":{"type":"number"},"height":{"type":"number"},
          "fill":{"type":"string","description":"Swatch"},"fillTint":{"type":"number","minimum":0,"maximum":100},
          "stroke":{"type":"string","description":"Swatch. Shapes have no outline without it; lines default to Black 1 pt."},
          "strokeWeight":{"type":"number"},"strokeTint":{"type":"number","minimum":0,"maximum":100},
          "strokeType":{"type":"string","enum":["solid","dashed","dotted"]},
          "strokeDash":{"type":"array","items":{"type":"number","minimum":0},"minItems":0,"maxItems":6,"description":"Custom dashes in pt: [dash, gap] (or 4 or 6 lengths; one: dash = gap). Wins over strokeType; [] solid"},
          "endCap":{"type":"string","enum":["butt","round","projecting"]},
          "opacity":{"type":"number","minimum":0,"maximum":100},
          "cornerRadius":{"type":"number"},"rotation":{"type":"number","description":"Degrees counter-clockwise"},
          "objectStyle":{"type":"string","description":"From objectStyles (or the document); the item's own fields override it"},
          "gradientAngle":{"type":"number","description":"Of a gradient fill or stroke, degrees counter-clockwise; default 0 (left to right)"},
          "wrap":{"type":"string","enum":["none","boundingBox","objectShape","jumpObject","nextColumn"],"description":"Text wrap: the text of other frames goes around the item"},
          "wrapOffset":{"$ref":"#/$defs/spacing","description":"Gap between the item and the wrapped text; objectShape uses top all round"},
          "wrapSide":{"type":"string","enum":["both","left","right","towardsSpine","awayFromSpine","largest"],"description":"Default both"},
          "wrapInverse":{"type":"boolean","description":"Keep the text inside the item"},
          "text":{"type":"string","description":"text: \\n starts a paragraph"},
          "style":{"type":"string","description":"text: paragraph style"},
          "paragraphs":{"type":"array","description":"text: after text","items":{"allOf":[{"$ref":"#/$defs/format"}],"type":"object","properties":{
            "text":{"type":"string"},"style":{"type":"string","description":"Paragraph style"},
            "conditions":{"type":"array","items":{"type":"string"},"description":"Conditional text: the whole paragraph with its break"},
            "runs":{"type":"array","items":{"allOf":[{"$ref":"#/$defs/format"}],"type":"object","properties":{"text":{"type":"string"},"style":{"type":"string","description":"Character style"},"marker":{"type":"string","enum":["pageNumber"],"description":"Instead of text: the page number, each page's own on a master"},"hyperlink":{"$ref":"#/$defs/hyperlink","description":"The run's text links (pages, not masters)"},"anchor":{"type":"string","description":"Names a text anchor at the run's start, for hyperlinks and bookmarks"},
              "conditions":{"type":"array","items":{"type":"string"},"description":"Conditional text"}}}}}}},
          "columns":{"type":"integer","minimum":1,"description":"text"},"columnGutter":{"type":"number","description":"text"},
          "inset":{"$ref":"#/$defs/spacing","description":"text"},
          "verticalAlign":{"type":"string","enum":["top","center","bottom","justify"],"description":"text"},
          "continueFrom":{"type":"string","description":"text: name of an earlier frame whose story continues here (no text of its own)"},
          "autoSize":{"type":"string","enum":["off","height","width","heightAndWidth","proportional"],"description":"text: the frame grows or shrinks to its text (height: down from its top)"},
          "autoSizeFrom":{"type":"string","enum":["topLeft","top","topRight","left","center","right","bottomLeft","bottom","bottomRight"],"description":"text: the point that stays put. Default top for height, left for width, else topLeft"},
          "autoSizeMinHeight":{"type":"number","minimum":0,"description":"text: never shorter than this"},
          "balanceColumns":{"type":"boolean","description":"text: columns end at the same depth"},
          "firstBaseline":{"type":"string","enum":["ascent","capHeight","leading","xHeight","emBox","fixed"],"description":"text: where the first baseline goes; default ascent"},
          "firstBaselineMin":{"type":"number","minimum":0,"description":"text: least distance from the top (inside the inset) to the first baseline; all of it with fixed"},
          "ignoreWrap":{"type":"boolean","description":"text: ignore other items' text wrap"},
          "opticalMargin":{"type":"number","minimum":0,"description":"text: Optical Margin Alignment of the story, the size in pt (use the type's size; punctuation hangs past the frame's edges); 0 off"},
          "path":{"type":"string","description":"image: absolute JPEG/PNG/TIFF/PSD path, or PDF/.ai (first page placed) (linked)"},
          "fit":{"type":"string","enum":["fill","fit","stretch","center","original"],"description":"image: default fill (crops)"},
          "imageRotation":{"type":"number","description":"image: turns the image inside its frame, degrees counter-clockwise, a multiple of 90; the frame stays"},
          "crop":{"type":"object","description":"image: the part shown, fractions (0..1) of the image upright and turned; the rest stays placed, hidden (re-croppable in InDesign); fit applies to the part; a larger frame shrinks to it","properties":{"x":{"type":"number","minimum":0,"maximum":1},"y":{"type":"number","minimum":0,"maximum":1},"width":{"type":"number","exclusiveMinimum":0,"maximum":1},"height":{"type":"number","exclusiveMinimum":0,"maximum":1}}},
          "rows":{"type":"array","items":{"type":"array","items":{"type":"string"}},"description":"table: cell texts"},
          "columnWidths":{"type":"array","items":{"type":"number"},"description":"table"},
          "headerRows":{"type":"integer","minimum":0,"description":"table"},"rowHeight":{"type":"number","description":"table: default 18 pt"},
          "cellStyle":{"type":"string","description":"table: paragraph style"},"headerStyle":{"type":"string","description":"table: paragraph style"},
          "headerFill":{"type":"string","description":"table: swatch"},"alternateFill":{"type":"string","description":"table: swatch of every other body row"},"cellInset":{"type":"number","description":"table"},
          "x2":{"type":"number","description":"line: end; default x + width"},"y2":{"type":"number","description":"line: default y + height"},
          "startArrow":{"type":"string","enum":["none","simple","simpleWide","triangle","triangleWide","barbed","curved","circle","circleSolid","square","squareSolid","bar"],"description":"line: arrowhead at x/y, sized by strokeWeight"},
          "endArrow":{"type":"string","enum":["none","simple","simpleWide","triangle","triangleWide","barbed","curved","circle","circleSolid","square","squareSolid","bar"],"description":"line: arrowhead at x2/y2"},
          "hyperlink":{"$ref":"#/$defs/hyperlink","description":"A click on the item goes there (pages, not masters)"}}},
        "hyperlink":{"type":"object","description":"One of url, page, anchor","properties":{
          "url":{"type":"string","description":"Web address; mailto: for email"},"page":{"type":"integer","minimum":0,"description":"0-based page of the document"},
          "anchor":{"type":"string","description":"A run's anchor (or one the document has)"},"name":{"type":"string","description":"Default the text"},
          "visible":{"type":"boolean","description":"Visible rectangle; default false"},"borderColor":{"type":"string","description":"Black (default), Blue, Red, Green..."}}},
        "bookmark":{"type":"object","required":["name"],"description":"One of page, anchor","properties":{
          "name":{"type":"string"},"page":{"type":"integer","minimum":0,"description":"0-based"},"anchor":{"type":"string"},
          "children":{"type":"array","description":"Nested bookmarks","items":{"$ref":"#/$defs/bookmark"}}}}}
        """;

    /// <summary>The members of <paramref name="members"/> as one line of JSON (it is checked to be valid JSON too).</summary>
    private static string Compact(string members)
    {
        var compact = System.Text.Json.Nodes.JsonNode.Parse("{" + members + "}")!.ToJsonString();
        return compact[1..^1];
    }

    /// <summary>An input schema: <paramref name="properties"/> (comma-separated members), the required names, and the spec's definitions.</summary>
    public static string Object(string properties, params string[] required) =>
        "{\"type\":\"object\",\"properties\":{" + properties + "},\"required\":[" + string.Join(",", required.Select(name => "\"" + name + "\"")) + "]," + Definitions + "}";
}
