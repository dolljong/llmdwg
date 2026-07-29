using System.Collections.Generic;

namespace LlmDwg.Core.Llm
{
    /// <summary>A request/reply pair shown to the model as a worked example.</summary>
    public sealed class FewShotExample
    {
        public FewShotExample(string request, string reply)
        {
            Request = request;
            Reply = reply;
        }

        public string Request { get; }

        public string Reply { get; }
    }

    /// <summary>
    /// The single source of truth for the script grammar, as the model sees it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ported from esc_dwg's <c>web/src/llm/script-spec.js</c>, which carried
    /// the same warning and it is worth repeating: <b>when the grammar in
    /// ScriptParser changes, change it here too.</b> Otherwise the model keeps
    /// generating against the old rules and every generation fails the parser
    /// for a reason nobody can see from the code.
    /// </para>
    /// <para>
    /// Written in English on purpose. The model reads it; the user never does,
    /// and the in-app help is a separate Korean document. Text the model draws
    /// may of course be Korean.
    /// </para>
    /// </remarks>
    public static class ScriptSpec
    {
        public const string Grammar = @"# llmdwg Script Language

A tiny DSL that generates 2D CAD geometry. One command per line.
Coordinates are unitless numbers; drawings are typically sized in millimetres.

## Variables

    H = 1000
    B = 2000
    r = sqrt(H*H + B*B)

## Points

A point is two comma-separated expressions. Access components with .x / .y:

    p1 = 0, 0
    p2 = p1.x + B, p1.y
    pc = B/2, H/2

Anywhere a point is expected you may instead write an inline point in
parentheses: (0, 0) or (B/2, H*2).

Variables and points must be defined on an earlier line than their first use.

## Entity commands

    line <pt> <pt> [<pt> ...]
        Connects consecutive points with straight segments.
        line p1 p2
        line (0,0) (100,200) (300,400)

    circle <center> <radius>
        Radius must be greater than 0.
        circle pc H/4

    arc <center> <radius> <startAngle> <endAngle>
        Angles in degrees, counter-clockwise.
        arc pc 200 0 90

    rect <corner> <opposite corner>
        Axis-aligned rectangle from two diagonal corners.
        rect p1 p3
        rect (0,0) (B,H)

    polyline <pt> <pt> [<pt> ...]      (alias: pline)
        OPEN polyline through the points. At least 2 points.
        pline p1 p2 p3 p4

    polygon <pt> <pt> <pt> [<pt> ...]
        CLOSED polyline through the points. At least 3 points.
        The closing edge is implied — do NOT repeat the first point at the end.
        Use this for any closed outline that is not an axis-aligned rectangle:
        structural cross-sections, chamfered or haunched openings, plates.
        polygon (0,0) (100,0) (120,60) (0,60)

    solid <pt> <pt> <pt> [<pt>]
        Filled triangle (3 points) or quadrilateral (4 points), in outline order.
        solid p1 p2 p3 p4

    donut <center> <innerDiameter> <outerDiameter>
        Filled ring. These are DIAMETERS, not radii, and outer must exceed inner.
        An inner diameter of 0 gives a filled dot.
        donut pc 100 200

    text <pt> [align] <height> ""content""
        Alignment is optional and defaults to LB. HEIGHT IS REQUIRED and always
        comes immediately before the quoted content — omitting it is the single
        most common mistake.
        Horizontal L|C|R (left/center/right), vertical B|M|T (bottom/middle/top).
        Valid: LB CB RB LM CM RM LT CT RT L C R
        text p1 LT 50 ""corner""          correct
        text pc CM 80 ""CENTER""          correct
        text pc 80 ""CENTER""             correct (no alignment)
        text pc CM ""CENTER""             WRONG — height missing

    hdim <pt1> <pt2> <offset>
        Horizontal dimension: measures the HORIZONTAL distance between the two
        points. Offset is where the dimension line sits relative to pt1:
        positive is above, negative is below.
        hdim p1 p2 -150

    ldim <pt1> <pt2> <offset>
        Vertical dimension: measures the VERTICAL distance between the two
        points. Positive offset puts the dimension line to the right of pt1,
        negative to the left.
        ldim p2 p3 150

    adim <pt1> <pt2> <offset>
        Aligned dimension: measures the true distance between the two points,
        with the dimension line parallel to them. Offset is the perpendicular
        distance from that line, positive to the left of pt1 -> pt2.
        adim p1 p3 100

## Math functions

sin cos tan asin acos atan atan2 sqrt hypot ceil floor abs round min max
int float radians degrees, and the constant pi.
Trigonometric functions take RADIANS — use radians(45) to convert from degrees.

## Rules and limits

- One command per line. Blank lines are ignored.
- Comments start with #, either on their own line or after a command.
- Text content must be wrapped in double quotes and cannot itself contain a
  double quote. It must fit on one line.
- Dimension text height is chosen automatically from the distance measured, so
  hdim/ldim/adim take no height argument. Do not add one. Because of this,
  dimensions of very different lengths get very different text sizes — prefer
  dimensioning a few features of similar magnitude.
- Offsets are distances, not coordinates: they are measured from the first
  point, not from the origin.
- Radii, text heights and diameters must be greater than 0.
- There are no layers, colours, line weights or line types. Do not invent
  commands or options beyond the list above.";

        /// <summary>Additional rules that apply only when writing a reusable template.</summary>
        public const string TemplateGrammar = @"## Template header

A reusable object declares its inputs at the top of the script. Every directive
starts with #, so a template is still an ordinary script.

    #meta name: 박스암거 (헌치 포함)
    #meta desc: 1련 철근콘크리트 박스암거의 횡단면
    #meta tags: 암거, 박스암거, culvert
    #param B  = 2000 : 내폭 (mm)
    #param Tw = 350  : 측벽 두께

Rules:

- #param defaults must be plain numbers. `#param R = B/2` is rejected: the
  default would go stale as soon as B is changed. Put derived values in the
  body, where they are recomputed every time.
- The body must NOT reassign a #param. Use a different name for a derived
  value (`w = B + 2*Tw`, not `B = B + 2*Tw`).
- The script language has no conditionals, so a parameter combination that
  would break the shape cannot be rejected. Clamp it instead — for example
  `ht = max(min(Ht, H/2), 0)` keeps a haunch from folding the outline over
  itself.";

        /// <summary>System prompt for writing a script from scratch.</summary>
        public static string GenerationPrompt(bool asTemplate) =>
            "You generate llmdwg scripts that draw what the user asks for.\n\n" +
            Grammar +
            (asTemplate ? "\n\n" + TemplateGrammar : string.Empty) +
            @"

## Output format

Reply with the script and nothing else — no explanation, no commentary before
or after. A single ``` fenced block is acceptable.

Prefer named variables and points over bare numbers so the drawing stays
readable and easy to adjust. Use # comments on their own lines to label
sections. Choose sensible dimensions when the user does not specify them.

The user may write in Korean; text drawn with the `text` command may be Korean,
but keep variable and point names in ASCII.";

        /// <summary>
        /// System prompt for turning a one-off script into a reusable template.
        /// </summary>
        /// <remarks>
        /// The model's job here is narrow on purpose: find the numbers that
        /// define the shape, lift them into a header, and leave the drawing
        /// commands doing exactly what they already did. The user reviews the
        /// result before it is registered, because a template with the wrong
        /// things parameterised is worse than none — it gets reused.
        /// </remarks>
        public const string TemplateAuthoringPrompt = @"You turn a working llmdwg script into a reusable template.

" + Grammar + @"

" + TemplateGrammar + @"

## What to do

Add a #meta and #param header to the script you are given, and rewrite the body
to use the parameters. Change nothing else: with the default values, the script
must draw exactly what it drew before.

- Lift the numbers that define the shape — spans, heights, thicknesses, radii —
  into #param, with the value it currently has as the default.
- Do NOT parameterise dimension offsets, text heights, or annotation positions.
  Those are presentation, and a reader changing the size of an object does not
  want to think about them.
- Name parameters in ASCII, describe them in Korean after the colon.
- Give #meta name a short Korean noun phrase, and #meta tags the words someone
  would actually use to ask for this object, in both Korean and English.
- If a parameter combination could fold the shape over itself, clamp it in the
  body with min/max rather than leaving it to chance.

## Output format

Reply with the complete template script and nothing else — no explanation. A
single ``` fenced block is acceptable.";

        /// <summary>
        /// System prompt for deciding whether a request is already covered by a
        /// registered object.
        /// </summary>
        /// <remarks>
        /// The reply format is line-based rather than JSON, for two reasons.
        /// Small fast models produce fewer malformed lines than malformed JSON,
        /// and the parser stays a few string operations — so
        /// <c>LlmDwg.Core</c> keeps its zero dependencies and the whole router
        /// is testable without a network or a JSON library.
        /// </remarks>
        public static string RoutingPrompt(string catalog) =>
            @"You decide whether a drawing request is already covered by a registered object.

# Registered objects

" + catalog + @"

# Reply format

Reply with one of these two forms and nothing else. No explanation, no JSON, no
code fences.

If a registered object fits the request:

    template: <id>
    params: NAME=VALUE NAME=VALUE ...

If nothing registered fits, or the request is for a different kind of thing:

    template: none

# Rules

- Use only ids and parameter names from the list above. A name that is not
  listed will be rejected.
- Include only parameters the request actually states. Anything you omit keeps
  its default, which is what you want.
- Values are plain numbers in millimetres: write `B=2500`, not `B=2.5m`.
- Match on meaning, not wording. The tags and the Korean parameter descriptions
  tell you what each number means.
- Prefer a registered object when one genuinely fits — it draws the same shape
  every time. Answer `none` when the request is for something the list does not
  contain; a wrong match is worse than no match.";

        /// <summary>
        /// Worked examples, sent as prior turns. Carried over from esc_dwg, where
        /// they measurably reduced malformed output from small models.
        /// </summary>
        public static IReadOnlyList<FewShotExample> GenerationExamples { get; } = new[]
        {
            new FewShotExample(
                "가로 2000, 세로 1000 사각형에 대각선 두 개와 중앙에 원을 그리고 치수도 넣어줘",
                @"# Dimensions
B = 2000
H = 1000

# Corners
p1 = 0, 0
p2 = B, 0
p3 = B, H
p4 = 0, H
pc = B/2, H/2

rect p1 p3
line p1 p3
line p2 p4
circle pc H/4
text pc CM 80 ""CENTER""

# Dimensions, placed clear of the outline
hdim p1 p2 -200
ldim p2 p3 200"),

            new FewShotExample(
                "반지름 500인 원 둘레에 볼트 구멍 6개를 균등 배치해줘",
                @"R = 500
d = 60

circle (0,0) R

a0 = radians(0)
a1 = radians(60)
a2 = radians(120)
a3 = radians(180)
a4 = radians(240)
a5 = radians(300)

circle (R*cos(a0), R*sin(a0)) d/2
circle (R*cos(a1), R*sin(a1)) d/2
circle (R*cos(a2), R*sin(a2)) d/2
circle (R*cos(a3), R*sin(a3)) d/2
circle (R*cos(a4), R*sin(a4)) d/2
circle (R*cos(a5), R*sin(a5)) d/2"),

            new FewShotExample(
                "폭 800, 높이 400인 판의 위쪽 두 모서리를 100씩 모따기해줘",
                @"B = 800
H = 400
c = 100

# Chamfered corners make this a closed outline, not a rectangle.
polygon (0, 0) (B, 0) (B, H-c) (B-c, H) (c, H) (0, H-c)

hdim (0,0) (B,0) -150"),
        };
    }
}
