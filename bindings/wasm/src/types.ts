// Shapes of the JSON the library takes and returns (include/coreidml.h), the same as in @coreidml/node. Options are
// sent as they are written here (camelCase, the names the library reads). Results name the fields callers rely on
// and keep an index signature, so fields a later library adds stay reachable. In WebAssembly every path is a path
// in the engine's in-memory file system: fonts, placed images and the images of a PDF import are files there (see
// CoreIdml.addFonts, addLinks and writeFile).

/** Any JSON object the library returns. */
export type JsonObject = { [key: string]: any };

// ---- Document specs ----------------------------------------------------------------------------------------------

/** Margins, insets: one value for every side, or each side. */
export interface Spacing {
  all?: number;
  top?: number;
  right?: number;
  bottom?: number;
  left?: number;
}

/** Character and paragraph formatting shared by styles, paragraphs and runs. */
export interface TextFormat {
  font?: string;
  fontStyle?: string;
  size?: number;
  leading?: number;
  /** A colour name from `colors`, or a built-in swatch such as `Black`. */
  color?: string;
  tint?: number;
  /** `left`, `center`, `right`, `justify`... */
  align?: string;
  spaceBefore?: number;
  spaceAfter?: number;
  firstLineIndent?: number;
  leftIndent?: number;
  rightIndent?: number;
  underline?: boolean;
  strikeThrough?: boolean;
  tracking?: number;
  caps?: string;
  position?: string;
  /** Text outline: a swatch (`None` removes it). With `color: "None"` the letters are hollow. */
  stroke?: string;
  /** Text outline weight in points. */
  strokeWeight?: number;
  strokeTint?: number;
  /** False italic in degrees, -85 to 85; positive leans right. */
  skew?: number;
  /** No Break: the line never breaks inside the text (a name, a number with its unit). */
  noBreak?: boolean;
  /** With `underline`: weight in points. */
  underlineWeight?: number;
  /** Points below the baseline. */
  underlineOffset?: number;
  /** Swatch; default the text colour. */
  underlineColor?: string;
  underlineTint?: number;
  /** `solid`, `dashed`, `dotted`, `wavy` or `thickThin`. */
  underlineType?: string;
  /** With `strikeThrough`: weight in points. */
  strikeThroughWeight?: number;
  /** Points above the baseline. */
  strikeThroughOffset?: number;
  /** Swatch; default the text colour. */
  strikeThroughColor?: string;
  strikeThroughTint?: number;
  /** `solid`, `dashed`, `dotted`, `wavy` or `thickThin`. */
  strikeThroughType?: string;
  /** Paragraphs and paragraph styles: `bullet`, `numbered` or `none`. InDesign draws the bullet or number; leave it out of the text. */
  list?: string;
  /** The bullet character; default `•`. */
  bullet?: string;
  /** Text after the bullet; default a tab. `^m` em space, `^>` en space. */
  bulletAfter?: string;
  /** `1` (default), `01`, `001`, `0001`, `a`, `A`, `i`, `I`. */
  numberFormat?: string;
  /** `^#` the number, `^1`-`^9` that level's number, a tab or `^t` a tab. Default `^#.^t`. */
  numberText?: string;
  /** 1-9; a level restarts after any paragraph of a higher level. */
  listLevel?: number;
  /** On a paragraph, restart the numbering at this number; on a style, the first number. */
  startAt?: number;
  /** Paragraphs and paragraph styles: tab stops, replacing the style's; `[]` clears them. Put a tab character in the text. */
  tabs?: TabSpec[];
  /** Paragraphs and paragraph styles: keep the last line with the next paragraph's first N lines (0 to 5; headings: 1). */
  keepWithNext?: number;
  /** Never break the paragraph across columns or frames. */
  keepTogether?: boolean;
  /** Lines kept before a column break (orphans; InDesign's default 2). */
  keepFirstLines?: number;
  /** Lines kept after a column break (widows; InDesign's default 2). */
  keepLastLines?: number;
  /** `anywhere` (default), `nextColumn`, `nextFrame`, `nextPage`, `nextOddPage` or `nextEvenPage`. */
  startParagraph?: string;
  /** Paragraphs and paragraph styles: drop cap this many lines deep (0 removes it). */
  dropCapLines?: number;
  /** Characters in the drop cap; default 1. */
  dropCapCharacters?: number;
  /** Character style of the drop cap. */
  dropCapStyle?: string;
  /** Character styles in sequence from the paragraph's start (a bold lead-in); `[]` clears them. */
  nestedStyles?: NestedStyleSpec[];
  /** Character styles on the text GREP expressions match; `[]` clears them. */
  grepStyles?: GrepStyleSpec[];
  /** Put the baselines on the document's baseline grid (`page.baselineGrid`). */
  alignToBaselineGrid?: boolean;
  /** With `alignToBaselineGrid`: only the first line snaps to the grid. */
  gridFirstLineOnly?: boolean;
  /** Span the frame's columns: 0 all, N the first N, 1 back to a single column. */
  spanColumns?: number;
  /** Split the paragraph's column into N sub-columns (1: none). */
  splitColumns?: number;
  /** Points between split sub-columns; default 6. */
  splitGutter?: number;
  /** A rule above the paragraph; the `ruleAbove...` fields turn it on too, `false` turns a style's off. */
  ruleAbove?: boolean;
  ruleAboveColor?: string;
  ruleAboveWeight?: number;
  /** Points up from the first baseline. */
  ruleAboveOffset?: number;
  ruleAboveTint?: number;
  /** `solid`, `dashed`, `dotted`, `wavy` or `thickThin`. */
  ruleAboveType?: string;
  /** `column` (default) or `text`. */
  ruleAboveWidth?: string;
  ruleAboveLeftIndent?: number;
  ruleAboveRightIndent?: number;
  /** A rule below the paragraph; the `ruleBelow...` fields turn it on too. */
  ruleBelow?: boolean;
  ruleBelowColor?: string;
  ruleBelowWeight?: number;
  /** Points down from the last baseline. */
  ruleBelowOffset?: number;
  ruleBelowTint?: number;
  ruleBelowType?: string;
  ruleBelowWidth?: string;
  ruleBelowLeftIndent?: number;
  ruleBelowRightIndent?: number;
  /** A box round the paragraph: a swatch, `None` removes it. */
  border?: string;
  /** Points, every side. */
  borderWeight?: number;
  borderTint?: number;
  borderType?: string;
  /** Points between the text and the border. */
  borderOffset?: Spacing;
  borderCornerRadius?: number;
  /** A background behind the paragraph: a swatch, `None` removes it. */
  shading?: string;
  /** InDesign's default is 20; 100 for the full colour. */
  shadingTint?: number;
  /** Points the shading reaches beyond the text. */
  shadingOffset?: Spacing;
  shadingCornerRadius?: number;
}

/** A nested style: a character style through (or up to) the `count`th delimiter. Give `through` or `upTo`. */
export interface NestedStyleSpec {
  /** Character style. */
  style: string;
  /** `words`, `characters`, `sentences`, `letters`, `digits`, `tabs`, `lineBreak`, `endNestedStyle`, or one character. */
  through?: string;
  /** Same values; the style ends before the delimiter. */
  upTo?: string;
  /** Default 1. */
  count?: number;
}

/** A GREP style: a character style on every match of an InDesign GREP expression. */
export interface GrepStyleSpec {
  /** Character style. */
  style: string;
  expression: string;
}

/** A tab stop. */
export interface TabSpec {
  /** Points from the frame's left edge, inside its inset. */
  position: number;
  /** `left` (default), `center`, `right` or `decimal` (`alignOn` sits on the stop). */
  align?: string;
  /** Repeated across the tab's space: `.`, `-`, `_`, `·` (up to 8 characters). */
  leader?: string;
  /** For `decimal`: the character to align on, default `.`. */
  alignOn?: string;
}

export interface StyleSpec extends TextFormat {
  name: string;
  basedOn?: string;
}

export interface ColorSpec {
  name: string;
  /** Four values, 0-100. */
  cmyk?: number[];
  /** Three values, 0-255. */
  rgb?: number[];
  /** `#RRGGBB`. */
  hex?: string;
  /** CIE L*a*b*: L 0-100, a and b -128 to 127. */
  lab?: number[];
  /** A spot colour: its own ink and plate (a PDF Separation); the values are its alternate. Default false. */
  spot?: boolean;
}

export interface GradientSpec {
  name: string;
  /** `linear` (default) or `radial`. */
  type?: string;
  /** At least two. */
  stops: GradientStopSpec[];
}

export interface GradientStopSpec {
  /** A colour swatch. */
  color: string;
  /** Percent, 0 to 100; default spaced evenly. */
  location?: number;
  /** Where it mixes half and half with the stop before, 13 to 87 percent; default 50. */
  midpoint?: number;
}

/** InDesign's arrowheads (Stroke panel Start and End). */
export type ArrowHead =
  | 'none' | 'simple' | 'simpleWide' | 'triangle' | 'triangleWide' | 'barbed' | 'curved'
  | 'circle' | 'circleSolid' | 'square' | 'squareSolid' | 'bar';

/** The look of frames and shapes; lengths in the spec's unit. */
export interface ObjectStyleSpec {
  name: string;
  basedOn?: string;
  fill?: string;
  fillTint?: number;
  stroke?: string;
  strokeWeight?: number;
  strokeTint?: number;
  strokeType?: 'solid' | 'dashed' | 'dotted';
  cornerRadius?: number;
  opacity?: number;
  /** Text frames: columns, gutter, inset and vertical alignment. */
  columns?: number;
  columnGutter?: number;
  inset?: Spacing;
  verticalAlign?: string;
}

export interface PageSetupSpec {
  /** A named size such as `A4`, `A5` or `Letter`. */
  size?: string;
  width?: number;
  height?: number;
  landscape?: boolean;
  margins?: Spacing;
  facingPages?: boolean;
  columns?: number;
  columnGutter?: number;
  bleed?: number;
  /** The document baseline grid, for paragraphs with `alignToBaselineGrid`. */
  baselineGrid?: BaselineGridSpec;
}

/** Grid lines every `increment` points (the body leading) from `start` (in the spec's unit; default 36 pt) below the top of the page or the top margin. */
export interface BaselineGridSpec {
  start?: number;
  increment: number;
  /** `page` (default) or `topMargin`. */
  relativeTo?: string;
}

export interface RunSpec extends TextFormat {
  /** The run's text; ignored with `marker`. */
  text?: string;
  /** Character style. */
  style?: string;
  /** Instead of text: `pageNumber`, the page number (each page's own on a master). */
  marker?: 'pageNumber';
  /** Conditional text: conditions of {@link DocumentSpec.conditions} (or the document) on this run. */
  conditions?: string[];
  /** The run's text is a hyperlink (on pages, not masters). */
  hyperlink?: HyperlinkSpec;
  /** Names a text anchor at the run's start, for hyperlinks and bookmarks. */
  anchor?: string;
}

/** Where a hyperlink goes: one of `url`, `page` and `anchor`. */
export interface HyperlinkSpec {
  /** A web address, or `mailto:` for an email address. */
  url?: string;
  /** A page of the document, 0-based. */
  page?: number;
  /** A run's anchor, or a text anchor the document has. */
  anchor?: string;
  /** The hyperlink's name; default its text. */
  name?: string;
  /** Visible rectangle; default false. */
  visible?: boolean;
  /** The rectangle's colour: `Black` (default), `Blue`, `Red`, `Green` and InDesign's other interface colours. */
  borderColor?: string;
}

/** A bookmark (the PDF outline): a title going to a page or an anchor, with bookmarks nested under it. */
export interface BookmarkSpec {
  name: string;
  /** A page of the document, 0-based. */
  page?: number;
  /** A text anchor's name. */
  anchor?: string;
  children?: BookmarkSpec[];
}

export interface ParagraphSpec extends TextFormat {
  text?: string;
  /** Paragraph style. */
  style?: string;
  runs?: RunSpec[];
  /** Conditional text: conditions on the whole paragraph, its break included. */
  conditions?: string[];
}

/** One item on a page: a text frame, an image, a table or a shape (`type`). Positions are in the spec's unit. */
export interface ItemSpec {
  /** `text` (the default), `image`, `table`, `rectangle`, `ellipse`, `line`... */
  type?: string;
  /** Frame name: a key for {@link FillData}. */
  name?: string;
  /** Script label: a key for {@link FillData}. */
  label?: string;
  /** XML tag the item is bound to. */
  tag?: string;
  layer?: string;
  x: number;
  y: number;
  width: number;
  height: number;
  x2?: number;
  y2?: number;
  fill?: string;
  fillTint?: number;
  /** Rectangles and ellipses have no outline unless `stroke` is given; lines default to Black, 1 pt. */
  stroke?: string;
  strokeWeight?: number;
  strokeTint?: number;
  strokeType?: 'solid' | 'dashed' | 'dotted';
  /**
   * Custom dashes in points (like strokeWeight): [dash, gap], four or six lengths, or one (dash = gap). InDesign's
   * "Dashed" stroke type; wins over strokeType. [] is solid.
   */
  strokeDash?: number[];
  /** Lines: the arrowhead at x/y and at x2/y2, sized by strokeWeight. */
  startArrow?: ArrowHead;
  endArrow?: ArrowHead;
  /** Ends of lines. */
  endCap?: 'butt' | 'round' | 'projecting';
  /** Opacity of the whole item, 0 to 100. */
  opacity?: number;
  cornerRadius?: number;
  rotation?: number;
  /** Object style; the item's own fields override it. */
  objectStyle?: string;
  /** Angle of a gradient fill or stroke, degrees counter-clockwise. */
  gradientAngle?: number;
  /** Text wrap around the item: `none`, `boundingBox`, `objectShape`, `jumpObject` or `nextColumn`. */
  wrap?: string;
  /** Gap between the item and the wrapped text (`objectShape` uses `top` all round). */
  wrapOffset?: Spacing;
  /** `both` (default), `left`, `right`, `towardsSpine`, `awayFromSpine` or `largest`. */
  wrapSide?: string;
  /** Keep the text inside the item instead. */
  wrapInverse?: boolean;
  /** Text of a text frame; may hold `{{placeholders}}`. */
  text?: string;
  /** Paragraph style of `text`. */
  style?: string;
  paragraphs?: ParagraphSpec[];
  columns?: number;
  columnGutter?: number;
  inset?: Spacing;
  verticalAlign?: string;
  /** Name of the frame this one continues (threaded text). */
  continueFrom?: string;
  /** Text frames: `off`, `height`, `width`, `heightAndWidth` or `proportional`; the frame grows or shrinks to its text. */
  autoSize?: string;
  /** The point that stays put: `topLeft`, `top`, `topRight`, `left`, `center`, `right`, `bottomLeft`, `bottom`, `bottomRight`. */
  autoSizeFrom?: string;
  autoSizeMinHeight?: number;
  /** Columns end at the same depth when the story ends in the frame. */
  balanceColumns?: boolean;
  /** `ascent` (default), `capHeight`, `leading`, `xHeight`, `emBox` or `fixed`. */
  firstBaseline?: string;
  /** Least distance from the frame's top (inside the inset) to the first baseline. */
  firstBaselineMin?: number;
  /** The frame's text ignores other items' text wrap. */
  ignoreWrap?: boolean;
  /** Optical Margin Alignment of the frame's story: the size in pt (the type's size for the intended overhang); 0 turns it off. */
  opticalMargin?: number;
  /** Image of an image item: a JPEG, PNG, TIFF or PSD in the in-memory file system, e.g. `/links/photo.jpg`. */
  path?: string;
  /** Image fit: `fill`, `fit`, `stretch`, `center` or `original`; with `crop`, of the part shown. */
  fit?: string;
  /** The image's turn inside its frame, degrees counter-clockwise: 0, 90, 180 or 270 (the frame stays). */
  imageRotation?: number;
  /**
   * The part of the image the frame shows, fractions (0..1) of the image upright and turned. The rest stays placed and
   * hidden, re-croppable in InDesign; a frame larger than the part shown shrinks to it.
   */
  crop?: { x?: number; y?: number; width?: number; height?: number };
  /** Table cells, row by row. */
  rows?: string[][];
  columnWidths?: number[];
  headerRows?: number;
  rowHeight?: number;
  cellStyle?: string;
  headerStyle?: string;
  headerFill?: string;
  /** Swatch of every other body row, from the first (zebra stripes). */
  alternateFill?: string;
  cellInset?: number;
  /** A click on the item goes to this URL, page or anchor (on pages, not masters). */
  hyperlink?: HyperlinkSpec;
  [field: string]: unknown;
}

export interface PageSpec {
  index?: number;
  margins?: Spacing;
  /** The master the page applies: its name or prefix, or `none`. Default the first master. */
  master?: string;
  items?: ItemSpec[];
}

/**
 * A master page: items shown on every page applying it. Fills the document's master of the same name or prefix
 * (`A-Master` exists in every new document); a name without a prefix gets the next free letter.
 */
export interface MasterSpec {
  /** `Prefix-Name` (`B-Chapter`; prefix 1 to 4 characters) or a name alone. */
  name: string;
  /** A master declared before (or in the document) whose items show behind this one's. */
  basedOn?: string;
  margins?: Spacing;
  /** On every page of the master (both pages with facing pages). */
  items?: ItemSpec[];
  /** On the left page of a two-page master only. */
  left?: ItemSpec[];
  /** On the right page of a two-page master only. */
  right?: ItemSpec[];
}

/** A document to create, or to add to one (`apply`): page setup, colours, styles, pages. */
export interface DocumentSpec {
  /** Unit of every length: `pt` (the default), `mm`, `cm`, `in`. */
  unit?: string;
  page?: PageSetupSpec;
  colors?: ColorSpec[];
  /** Gradient swatches, after colours: use the name as a fill, stroke or text colour. */
  gradients?: GradientSpec[];
  /** Object styles, applied with `objectStyle` on items. */
  objectStyles?: ObjectStyleSpec[];
  paragraphStyles?: StyleSpec[];
  characterStyles?: StyleSpec[];
  /** Master pages, built after the styles and before the pages. */
  masters?: MasterSpec[];
  pages?: PageSpec[];
  /** Conditions of conditional text, used by paragraphs' and runs' `conditions`. */
  conditions?: ConditionSpec[];
  /** Bookmarks (the PDF outline), made after the pages. */
  bookmarks?: BookmarkSpec[];
  [field: string]: unknown;
}

/**
 * A condition of conditional text. Text whose conditions are all hidden is kept in the document but not shown, laid
 * out or exported, as in InDesign. A condition the document has already is changed (only the fields given).
 */
export interface ConditionSpec {
  /** No spaces: a run lists its conditions separated by spaces. */
  name: string;
  /** Default true. */
  visible?: boolean;
  /** How InDesign marks the text on screen (never in print). Default `underline`. */
  indicator?: 'highlight' | 'underline';
  /** One of InDesign's UI colours: `LightBlue`, `Red`, `Green`, `Blue`, `Gray`, ... Default the next unused. */
  indicatorColor?: string;
  /** Default `wavy`. */
  underlineStyle?: 'solid' | 'wavy' | 'dashed';
}

// ---- Filling and editing -----------------------------------------------------------------------------------------

/** Data for `fill`. Keys match frame names, script labels, XML tags, then `{{key}}` placeholders. */
export interface FillData {
  text?: Record<string, string>;
  /** Image keys to JPEG, PNG, TIFF or PSD files of the in-memory file system, e.g. `/links/photo.jpg`. */
  images?: Record<string, string>;
  /** Image fit: `fill` (the default), `fit`, `stretch`, `center` or `original`. */
  fit?: string;
  [field: string]: unknown;
}

export interface FillReport extends JsonObject {
  /** Places filled, per key. */
  filled: Record<string, number>;
  /** Keys that matched nothing. */
  missing: string[];
}

export interface ImportXmlOptions {
  /** Structure element to import onto, e.g. `/Root/article[2]`; the root by default. */
  at?: string;
  /** Fit of images placed from `href`. */
  fit?: string;
  /** Nested inline tags to character styles, e.g. `{ b: 'Bold' }`. */
  characterStyles?: Record<string, string>;
  /** Only relink images from `href`; never measure or fit them again. */
  relinkOnly?: boolean;
  [option: string]: unknown;
}

export interface ImportXmlReport extends JsonObject {
  updated: number;
  added: number;
  deleted: number;
  unmatched: string[];
  warnings: string[];
}

// ---- Reading -----------------------------------------------------------------------------------------------------

export interface SummaryOptions {
  /** Characters of text per frame and story: 0 for none, -1 for all. Default 200. */
  maxTextLength?: number;
  /** Adds every story's indexed content runs (the indices `setRunText` takes). */
  includeRuns?: boolean;
  /** Styles, swatches, layers, tags and fonts. Default true. */
  includeResources?: boolean;
  /** Only these 0-based pages, with their stories and links. */
  pages?: number[];
  /** Only these parts: `pages`, `offPage`, `stories`, `links`, `resources`, `conditions`, `hyperlinks`, `masters`. */
  sections?: Array<'pages' | 'offPage' | 'stories' | 'links' | 'resources' | 'conditions' | 'hyperlinks' | 'masters'>;
}

export interface ItemSummary extends JsonObject {
  id: string;
  kind: string;
  name?: string;
  label?: string;
  tag?: string;
  /** Page-relative position in points. */
  x: number;
  y: number;
  width: number;
  height: number;
  storyId?: string;
  text?: string;
  /** The story probably does not fit its frames (an estimate). */
  likelyOverset?: boolean;
  linkId?: string;
  imageUri?: string;
  /** The placed image's clipping path: `detectEdges`, `alphaChannel`, `photoshopPath` or `userModifiedPath`; absent when clipped to its frame only. */
  clipping?: string;
  /** The Photoshop path a `photoshopPath` clipping uses (its name in the image file). */
  clippingPath?: string;
  /** The object style applied to the item, when it is not a built-in one (`[None]`, `[Normal Text Frame]`, ...). */
  objectStyle?: string;
}

export interface PageSummary extends JsonObject {
  index: number;
  id: string;
  spreadId: string;
  name: string;
  width: number;
  height: number;
  /** The master the page applies (`A-Master`); absent for none. */
  master?: string;
  /** The page's spread hides master items (Hide Master Items). */
  masterItemsHidden?: boolean;
  items: ItemSummary[];
}

/** A master page: what repeats on the pages applying it. */
export interface MasterSummary extends JsonObject {
  id: string;
  /** `A-Master`: prefix, hyphen, base name. */
  name: string;
  /** What the Pages panel shows on the pages applying it (`A`). */
  prefix: string;
  /** The master whose items show behind this one's. */
  basedOn?: string;
  /** Indices of the pages applying it. */
  usedBy: number[];
  /** Its pages (left and right with facing pages) and their items, positions relative to that page. */
  pages: MasterPageSummary[];
}

export interface MasterPageSummary extends JsonObject {
  /** `left` or `right` in a two-page master; absent in a one-page master. */
  side?: 'left' | 'right';
  width: number;
  height: number;
  items: ItemSummary[];
}

export interface RunSummary extends JsonObject {
  index: number;
  text: string;
  paragraphStyle?: string;
  characterStyle?: string;
  /** `body`, `cell column:row`, `footnote` or `note`. */
  scope: string;
  /** Holds special characters (a page number): `setRunText` needs `force`. */
  special?: boolean;
  /** Recorded with Track Changes. `deleted` text is not shown (nor in the story text); it keeps its index. */
  change?: "inserted" | "deleted" | "moved";
  /** Conditional text: the names of the conditions applied to the run. */
  conditions?: string[];
  /** Its conditions are all hidden: InDesign does not show it (nor the story text); it keeps its index. */
  hidden?: boolean;
}

export interface StorySummary extends JsonObject {
  id: string;
  text?: string;
  wordCount: number;
  runCount: number;
  tables: number;
  /** Frames showing the story, in thread order. */
  frames: string[];
  runs?: RunSummary[];
}

export interface LinkSummary extends JsonObject {
  id: string;
  uri: string;
  format?: string;
  frameId?: string;
  pageIndex?: number;
  /** `spread`, `master` or `story` (anchored in text). */
  location: string;
  actualPpi?: string;
  effectivePpi?: string;
}

/** What `summary` returns. Sections left out by the options are missing. */
export interface DocumentSummary extends JsonObject {
  domVersion: string;
  pageWidth: number;
  pageHeight: number;
  facingPages: boolean;
  pageCount: number;
  pages?: PageSummary[];
  offPage?: ItemSummary[];
  stories?: StorySummary[];
  links?: LinkSummary[];
  paragraphStyles?: string[];
  characterStyles?: string[];
  objectStyles?: string[];
  swatches?: string[];
  /** The spot inks the document prints on, one plate each (absent when none). */
  spotInks?: string[];
  layers?: string[];
  tags?: string[];
  fonts?: string[];
  /** Conditional text conditions, `visible` as shown now. Left out when the document has none. */
  conditions?: ConditionSummary[];
  /** Saved visibilities of the conditions; `active` is the set applied last. */
  conditionSets?: ConditionSetSummary[];
  /** Hyperlinks and cross-references. Left out when the document has none. */
  hyperlinks?: HyperlinkSummary[];
  /** Bookmarks as a tree of titles (the PDF outline). */
  bookmarks?: BookmarkSummary[];
  /** Master pages and their items (with a page filter, those the pages show). */
  masters?: MasterSummary[];
  /** Named text anchors: where hyperlinks, cross-references and bookmarks can go in the text. */
  anchors?: AnchorSummary[];
}

export interface ConditionSummary extends JsonObject {
  name: string;
  visible: boolean;
}

export interface ConditionSetSummary extends JsonObject {
  name: string;
  active?: boolean;
  /** The conditions the set shows; it hides the others. */
  visible: string[];
}

export interface HyperlinkSummary extends JsonObject {
  name: string;
  /** What the link is on. */
  source: 'text' | 'crossReference' | 'pageItem' | 'unknown';
  /** The linked text (text and cross-reference sources). */
  text?: string;
  /** The story holding the text, or the page item. */
  sourceId?: string;
  /** Destination: a URL, a page (its name), or a text anchor (its name). */
  url?: string;
  page?: string;
  anchor?: string;
  /** Hidden from InDesign's Hyperlinks panel (tables of contents and indexes make these). */
  hidden?: boolean;
  /** The hyperlink's id (`idml_hyperlinks` takes it, or the name). */
  id?: string;
  /** A cross-reference's format, e.g. `Full Paragraph & Page Number`. */
  format?: string;
}

export interface BookmarkSummary extends JsonObject {
  title: string;
  children?: BookmarkSummary[];
  id?: string;
  /** Destination: a page (its name), a text anchor (its name) or a page item (its id). */
  page?: string;
  anchor?: string;
  itemId?: string;
}

export interface AnchorSummary extends JsonObject {
  name: string;
  storyId: string;
  /** A paragraph destination (what cross-references to a paragraph point at). */
  paragraph?: boolean;
}

export interface XmlNode extends JsonObject {
  tag: string;
  id: string;
  path: string;
  /** `story`, `frame` or `graphic`. */
  boundTo?: string;
  contentId?: string;
  attributes?: Record<string, string>;
  text?: string;
  children?: XmlNode[];
}

export interface ValidationIssue extends JsonObject {
  severity: string;
  code: string;
  message: string;
  part?: string;
}

export interface ValidationReport extends JsonObject {
  isValid: boolean;
  issues: ValidationIssue[];
}

export interface DiffChange extends JsonObject {
  /** `story-added`, `story-removed`, `run-changed`, `runs-restructured`, `link-changed`, `link-added`, `link-removed`, `page-count`, `item-added`, `item-removed`, `item-geometry` (page-relative bounds), `item-changed` (changed settings as name=value), `shown-text-changed` (conditional text hidden or shown: the story's shown text before and after). */
  kind: string;
  id?: string;
  runIndex?: number;
  before?: string;
  after?: string;
}

export interface DiffReport extends JsonObject {
  identical: boolean;
  changes: DiffChange[];
}

// ---- PDF ---------------------------------------------------------------------------------------------------------

/** Called after each page with the pages done and the total. Returning `false` cancels; so does throwing. */
export type ProgressCallback = (done: number, total: number) => boolean | void;

/** How a PDF call is followed and stopped. These two are not sent to the library. */
export interface ProgressOptions {
  onProgress?: ProgressCallback;
  /**
   * Aborting cancels the call after the current page. It matters for `IdmlWorker`, where the page stays free while
   * the worker renders (see its notes on cross-origin isolation); a synchronous call checks it between pages.
   */
  signal?: AbortSignal;
}

export interface PdfExportOptions extends ProgressOptions {
  /** 1-based page numbers; every page by default. */
  pages?: number[];
  /** Folders of the in-memory file system with .ttf, .otf or .ttc files. Default: `['/fonts']` once it has files. */
  fontDirectories?: string[];
  /** The engine finds no system fonts in WebAssembly; `false` says so explicitly. */
  useSystemFonts?: boolean;
  /** Font family replacements, e.g. `{ 'Minion Pro': 'Liberation Serif' }`. */
  substitutions?: Record<string, string>;
  /** Families tried, in order, for a font that is not found. */
  fallbackFamilies?: string[];
  /** Folders searched for placed images by file name. Default: `['/links']` once it has files. */
  linkDirectories?: string[];
  /** A link's file name (or URI) to a file of the in-memory file system. */
  linkRemap?: Record<string, string>;
  /** Where the .idml would live in the in-memory file system, so relative links resolve. */
  documentPath?: string;
  /** Downsamples placed images above this resolution at their placed size. Off by default. */
  maxImageDpi?: number;
  /** Quality (1-100) of JPEGs re-encoded by `maxImageDpi`. Default 85. */
  jpegQuality?: number;
  /** Draws a box where an image is missing. */
  markMissingImages?: boolean;
  /** Draws the items of master spreads. Default true. */
  includeMasterItems?: boolean;
  /** Pages with the document's bleed around the trim size (TrimBox inside MediaBox and BleedBox). Default false: trim-size pages. */
  includeBleed?: boolean;
  /**
   * Printer's marks, as InDesign draws them: `crop`, `bleed`, `registration`, `colorBars`, `pageInformation`, or
   * `all`. The page grows to hold them (TrimBox and BleedBox inside). Default none.
   */
  printerMarks?: Array<'all' | 'crop' | 'bleed' | 'registration' | 'colorBars' | 'pageInformation'>;
  /** Weight of the printer's marks in points. Default 0.25. */
  markWeight?: number;
  /** Distance of the crop marks from the trim in points. Default 6. */
  markOffset?: number;
  /**
   * PDF/X for print: `X-4` (transparency kept) or `X-1a` (PDF/X-1a:2001: refuses documents that need transparency
   * flattening or RGB/Lab conversion). Needs `outputProfile` (or `outputProfileBase64`); none is bundled.
   */
  pdfX?: 'X-4' | 'X-1a';
  /** PDF/X: path of the CMYK ICC profile of the printing condition (the output intent). */
  outputProfile?: string;
  /** PDF/X: the output profile's bytes in base64, instead of a path. */
  outputProfileBase64?: string;
  /** PDF/X: printing condition name. Default: the profile's description. */
  outputCondition?: string;
  /** PDF/X: registered condition identifier (`CGATS TR 001`, `FOGRA39`). Default: `outputCondition`. */
  outputConditionIdentifier?: string;
  /** PDF/X-4: path of an RGB ICC profile for RGB colours and images. Default: a built-in sRGB profile. */
  rgbProfile?: string;
  /** PDF/X-4: the RGB profile's bytes in base64, instead of a path (default: the built-in sRGB). */
  rgbProfileBase64?: string;
  /** Link annotations for the document's hyperlinks and cross-references (URLs, pages, text anchors). Default true. */
  includeHyperlinks?: boolean;
  /** The document's bookmarks as the PDF outline. Default true. */
  includeBookmarks?: boolean;
  /** Title in the PDF's metadata. */
  title?: string;
  [option: string]: unknown;
}

export interface PdfImportOptions extends ProgressOptions {
  /** 1-based page numbers; every page by default. */
  pages?: number[];
  /** Where extracted images are written in the in-memory file system. Default: a new `/import/<n>` folder, removed when the document is closed. */
  imageDirectory?: string;
  preserveLineBreaks?: boolean;
  /** Rebuilds vector shapes. Default true. */
  importShapes?: boolean;
  /** Font folders the fonts the PDF uses are checked against. Default: `['/fonts']` once it has files. */
  fontDirectories?: string[];
  useSystemFonts?: boolean;
  [option: string]: unknown;
}

/** A font that was not found, and what was drawn instead. */
export interface FontSubstitution extends JsonObject {
  requestedFamily: string;
  requestedStyle: string;
  usedFont: string;
  reason: string;
  embeddingRestricted: boolean;
  stories: string[];
  pages: string[];
}

export interface PdfExportReport extends JsonObject {
  pageCount: number;
  missingFonts: FontSubstitution[];
  missingImages: string[];
  oversetStories: string[];
  warnings: string[];
}

export interface ImportedFont extends JsonObject {
  family: string;
  style: string;
  pdfFontName: string;
  pages: number[];
  /** Whether the font is in the folders given (missing when no folders were given). */
  available?: boolean;
}

export interface PdfImportReport extends JsonObject {
  textFrames: number;
  imageFrames: number;
  shapes: number;
  /** Files written to `imageDirectory`. */
  images: string[];
  fonts: ImportedFont[];
  warnings: string[];
}

/** What `exportPdfBytes` returns. */
export interface PdfExport {
  pdf: Uint8Array;
  report: PdfExportReport;
}
