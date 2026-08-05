using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using LlmDwg.Core.Script;

namespace LlmDwg.Cad
{
    /// <summary>What a <see cref="CadGenerator.Draw"/> call produced.</summary>
    public sealed class DrawResult
    {
        public DrawResult(int entityCount, Extents3d? extents, IReadOnlyList<string> warnings)
        {
            EntityCount = entityCount;
            Extents = extents;
            Warnings = warnings;
        }

        public int EntityCount { get; }

        /// <summary>Bounding box of what was drawn, or null when nothing had extents.</summary>
        public Extents3d? Extents { get; }

        /// <summary>
        /// Non-fatal problems worth telling the user about — the drawing was
        /// still created.
        /// </summary>
        public IReadOnlyList<string> Warnings { get; }
    }

    /// <summary>
    /// Turns parsed geometry into AutoCAD entities in model space.
    /// Replaces esc_dwg's <c>dxf-generator.js</c>; the parser feeding it is
    /// unchanged, which is the whole point of the <see cref="EntityDef"/> seam.
    /// </summary>
    public static class CadGenerator
    {
        /// <summary>
        /// Draw every entity, or none of them.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Construction happens before the transaction opens, so a bad entity
        /// throws while the database is still untouched. Half a drawing is worse
        /// than no drawing: the user cannot tell which parts are missing, and the
        /// repair loop would be reasoning about a script whose output it can no
        /// longer see.
        /// </para>
        /// <para>
        /// One transaction per call, which is one Ctrl+Z. Splitting a script
        /// across several would make the user press undo once per entity.
        /// </para>
        /// </remarks>
        /// <param name="db">Target database — normally the active document's.</param>
        /// <param name="entities">Output of <see cref="ScriptParser.Parse"/>.</param>
        public static DrawResult Draw(Database db, IReadOnlyList<EntityDef> entities)
        {
            IReadOnlyList<Entity> built = BuildAll(db, entities, out IReadOnlyList<string> warnings);
            return Commit(db, built, warnings);
        }

        /// <summary>
        /// Build every entity without touching the database.
        /// </summary>
        /// <remarks>
        /// Split out so the placement jig can preview the geometry before it
        /// exists in the drawing. The caller owns what comes back: either pass
        /// it to <see cref="Commit"/>, which takes ownership, or dispose it.
        /// </remarks>
        public static IReadOnlyList<Entity> BuildAll(
            Database db, IReadOnlyList<EntityDef> entities, out IReadOnlyList<string> warnings)
        {
            if (db == null)
            {
                throw new ArgumentNullException(nameof(db));
            }

            if (entities == null)
            {
                throw new ArgumentNullException(nameof(entities));
            }

            var collected = new List<string>();
            WarnAboutKoreanText(db, entities, collected);
            warnings = collected;

            // An entity not yet appended to a block table record is ordinary
            // managed memory, so failing here costs nothing but the objects
            // already built — which is why they are disposed.
            var built = new List<Entity>(entities.Count);
            try
            {
                foreach (EntityDef def in entities)
                {
                    built.Add(Build(db, def));
                }
            }
            catch
            {
                foreach (Entity e in built)
                {
                    e.Dispose();
                }

                throw;
            }

            return built;
        }

        /// <summary>Append built entities to model space in a single transaction.</summary>
        /// <remarks>Takes ownership: the entities belong to the database afterwards.</remarks>
        public static DrawResult Commit(
            Database db, IReadOnlyList<Entity> built, IReadOnlyList<string>? warnings = null)
        {
            Extents3d? extents = null;

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var blockTable = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var modelSpace = (BlockTableRecord)tr.GetObject(
                    blockTable[BlockTableRecord.ModelSpace], OpenMode.ForWrite);

                foreach (Entity entity in built)
                {
                    modelSpace.AppendEntity(entity);
                    tr.AddNewlyCreatedDBObject(entity, true);
                    ApplyCurrentDimSettings(db, entity);
                    extents = Union(extents, TryGetExtents(entity));
                }

                tr.Commit();
            }

            return new DrawResult(built.Count, extents, warnings ?? Array.Empty<string>());
        }

        /// <summary>Move every entity by a displacement, in place.</summary>
        public static void Move(IReadOnlyList<Entity> entities, Vector3d displacement)
        {
            if (displacement.IsZeroLength())
            {
                return;
            }

            Matrix3d transform = Matrix3d.Displacement(displacement);
            foreach (Entity entity in entities)
            {
                entity.TransformBy(transform);
            }
        }

        // ─── Entity construction ────────────────────────────────────────────

        private static Entity Build(Database db, EntityDef def)
        {
            switch (def)
            {
                case LineDef line:
                    return Defaults(db, new Line(P3(line.Start), P3(line.End)));

                case CircleDef circle:
                    return Defaults(db, new Circle(P3(circle.Center), Vector3d.ZAxis, circle.Radius));

                case ArcDef arc:
                    // The script language uses degrees because that is what a
                    // person — and a language model — reasons in; the API is
                    // radians. Converting here rather than in the parser keeps
                    // EntityDef in the units the script was written in, so a
                    // round-trip back to script text stays lossless.
                    return Defaults(db, new Arc(
                        P3(arc.Center), arc.Radius, Radians(arc.StartAngle), Radians(arc.EndAngle)));

                case RectDef rect:
                    return Defaults(db, BuildRect(rect));

                case PolylineDef polyline:
                    return Defaults(db, BuildPolyline(polyline.Points, polyline.Closed));

                case DonutDef donut:
                    return Defaults(db, BuildDonut(donut));

                case SolidDef solid:
                    return Defaults(db, BuildSolid(solid.Points));

                case TextDef text:
                    return BuildText(db, text);

                case DimensionDef dimension:
                    return BuildDimension(db, dimension);

                default:
                    throw new InvalidOperationException(
                        "작도할 수 없는 엔티티 종류입니다: " + def.Kind);
            }
        }

        private static Polyline BuildRect(RectDef rect)
        {
            var corners = new[]
            {
                new Point(rect.P1.X, rect.P1.Y),
                new Point(rect.P2.X, rect.P1.Y),
                new Point(rect.P2.X, rect.P2.Y),
                new Point(rect.P1.X, rect.P2.Y),
            };

            return BuildPolyline(corners, closed: true);
        }

        private static Polyline BuildPolyline(IReadOnlyList<Point> points, bool closed)
        {
            var polyline = new Polyline(points.Count);
            for (int i = 0; i < points.Count; i++)
            {
                polyline.AddVertexAt(i, new Point2d(points[i].X, points[i].Y), 0d, 0d, 0d);
            }

            polyline.Closed = closed;
            return polyline;
        }

        /// <summary>
        /// A donut is a closed two-vertex polyline of semicircular arcs, drawn
        /// with a constant width — exactly what AutoCAD's own DONUT command
        /// produces, and what esc_dwg emitted to DXF.
        /// </summary>
        private static Polyline BuildDonut(DonutDef donut)
        {
            // The polyline runs along the *centre* of the ring's wall, so its
            // radius is the mean of the two, and the width is their difference.
            // Both inputs are diameters, hence the 4 rather than a 2.
            double centreRadius = (donut.InnerDiameter + donut.OuterDiameter) / 4d;
            double width = (donut.OuterDiameter - donut.InnerDiameter) / 2d;

            var polyline = new Polyline(2);
            // Bulge 1 is a half-circle; two of them close the ring.
            polyline.AddVertexAt(0,
                new Point2d(donut.Center.X - centreRadius, donut.Center.Y), 1d, width, width);
            polyline.AddVertexAt(1,
                new Point2d(donut.Center.X + centreRadius, donut.Center.Y), 1d, width, width);
            polyline.Closed = true;
            return polyline;
        }

        /// <summary>
        /// A filled triangle or quadrilateral.
        /// </summary>
        /// <remarks>
        /// SOLID stores its corners in Z order, not around the outline: given
        /// points a-b-c-d walking the perimeter, the third and fourth slots take
        /// d and c. Feed it the outline order directly and it renders as a
        /// bowtie — the single most common way to get this entity wrong.
        /// </remarks>
        private static Solid BuildSolid(IReadOnlyList<Point> points)
        {
            Point3d a = P3(points[0]);
            Point3d b = P3(points[1]);
            Point3d c = P3(points[2]);

            if (points.Count == 3)
            {
                // A triangle is a quadrilateral whose last corner is repeated.
                return new Solid(a, b, c, c);
            }

            Point3d d = P3(points[3]);
            return new Solid(a, b, d, c);
        }

        private static DBText BuildText(Database db, TextDef def)
        {
            var text = new DBText();
            text.SetDatabaseDefaults(db);

            Point3d position = P3(def.Position);
            text.TextString = def.Content;
            text.Height = def.Height;
            text.Position = position;
            text.HorizontalMode = ToHorizontalMode(def.Horizontal);
            text.VerticalMode = ToVerticalMode(def.Vertical);

            // Position is only honoured for left/baseline text. Under any other
            // alignment AutoCAD places the string from AlignmentPoint and ignores
            // Position entirely, so leaving it at the origin silently stacks
            // every aligned label there. (DXF has the same rule spelled as the
            // second alignment point.)
            if (text.HorizontalMode != TextHorizontalMode.TextLeft ||
                text.VerticalMode != TextVerticalMode.TextBase)
            {
                text.AlignmentPoint = position;
            }

            return text;
        }

        /// <summary>
        /// Build a dimension in the drawing's own dimension style.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>Nothing about the annotation is set here, deliberately.</b> Text
        /// height, arrowhead size, extension line gaps and decimal places all
        /// come from the drawing's current DIMSTYLE, which is where a CAD user's
        /// drawing standard already lives.
        /// </para>
        /// <para>
        /// This used to override all of them per entity, sized at 4% of what
        /// each dimension measured. Two things were wrong with that. Dimensions
        /// this add-in drew looked nothing like the ones drawn by hand beside
        /// them, and editing DIMSTYLE afterwards — the one place a user expects
        /// to control annotation — moved every dimension in the drawing except
        /// these. Per-entity overrides win over the style by design, so the
        /// setting the user reached for was the one that had no effect.
        /// </para>
        /// <para>
        /// The trade is that a drawing whose style is wrong for its size now
        /// shows it: stock Standard is 2.5 units of text at DIMSCALE 1, which is
        /// invisible on a 2,700 mm culvert. That is the better failure — it is
        /// fixed once in DIMSTYLE, for every dimension in the drawing, instead
        /// of being papered over on the ones this add-in happens to create.
        /// </para>
        /// <para>
        /// The style id alone is not the whole picture, though — see
        /// <see cref="ApplyCurrentDimSettings"/>, which finishes the job once the
        /// entity is in the database.
        /// </para>
        /// </remarks>
        private static Dimension BuildDimension(Database db, DimensionDef def)
        {
            Point3d p1 = P3(def.P1);
            Point3d p2 = P3(def.P2);
            Point3d dimLinePoint = DimensionLinePoint(def);

            // An empty override string means "show what you measured".
            Dimension dimension = def.Dimension == DimensionKind.Aligned
                ? new AlignedDimension(p1, p2, dimLinePoint, string.Empty, db.Dimstyle)
                : (Dimension)new RotatedDimension(
                    def.Dimension == DimensionKind.Horizontal ? 0d : Math.PI / 2d,
                    p1, p2, dimLinePoint, string.Empty, db.Dimstyle);

            dimension.SetDatabaseDefaults(db);
            return dimension;
        }

        /// <summary>
        /// Adopt the drawing's current dimension variable state, style overrides
        /// and all.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Passing <c>db.Dimstyle</c> to the constructor gets the named style but
        /// misses everything set on top of it. Typing <c>DIMSCALE 100</c> at the
        /// command line does not edit the style — it establishes a style
        /// override, and the number lives in the system variable. DIMLINEAR
        /// stamps that override onto what it draws; a dimension built through
        /// the API does not, and comes out at the style's value instead.
        /// </para>
        /// <para>
        /// So a user who changed DIMSCALE and drew again got the old scale, with
        /// the dimension AutoCAD's own command had just drawn beside it at the
        /// new one. Copying the current settings across is what makes the two
        /// indistinguishable — which is the whole contract here, and is checked
        /// by drawing one of each in tools/smoke.ps1 and comparing.
        /// </para>
        /// <para>
        /// Nothing is chosen here. The values come from the drawing, and only
        /// the ones already differing from the style are recorded as overrides —
        /// so with the variables left alone, which is the usual case, the
        /// dimension carries none at all and a later edit to the style still
        /// moves it.
        /// </para>
        /// <para>
        /// <b>Must run after the entity is in the database.</b> Called on a
        /// free-floating dimension the pair silently does nothing — no
        /// exception, no effect — because there is no resolved style to record
        /// the difference against. That is why this is not in
        /// <see cref="BuildDimension"/> with the rest of the construction, and
        /// why the fix looked like it worked long before it did.
        /// </para>
        /// </remarks>
        private static void ApplyCurrentDimSettings(Database db, Entity entity)
        {
            if (!(entity is Dimension dimension))
            {
                return;
            }

            using (DimStyleTableRecord current = db.GetDimstyleData())
            {
                dimension.SetDimstyleData(current);
            }
        }

        /// <summary>
        /// Where the dimension line sits.
        /// </summary>
        /// <remarks>
        /// The script's offset is a distance from the first point, not a
        /// coordinate, and each command measures it differently. Only the line's
        /// position matters — AutoCAD projects the measured points onto it — so
        /// the along-the-line coordinate is set to the midpoint, which is where
        /// the text wants to sit anyway.
        /// </remarks>
        private static Point3d DimensionLinePoint(DimensionDef def)
        {
            double midX = (def.P1.X + def.P2.X) / 2d;
            double midY = (def.P1.Y + def.P2.Y) / 2d;

            switch (def.Dimension)
            {
                // Positive offset is above the first point, negative below.
                case DimensionKind.Horizontal:
                    return new Point3d(midX, def.P1.Y + def.Offset, 0d);

                // Positive offset is to the right of the first point.
                case DimensionKind.Vertical:
                    return new Point3d(def.P1.X + def.Offset, midY, 0d);

                // Perpendicular to p1→p2, positive to its left.
                default:
                {
                    double dx = def.P2.X - def.P1.X;
                    double dy = def.P2.Y - def.P1.Y;
                    double length = def.Span;
                    double nx = -dy / length;
                    double ny = dx / length;
                    return new Point3d(midX + (nx * def.Offset), midY + (ny * def.Offset), 0d);
                }
            }
        }

        /// <summary>
        /// How many entities model space currently holds.
        /// </summary>
        /// <remarks>
        /// Reported either side of a draw so the user — and the headless check in
        /// tools/smoke.ps1 — can see that the entities really landed in the
        /// database, rather than only that the loop ran without throwing.
        /// </remarks>
        public static int CountModelSpaceEntities(Database db)
        {
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var blockTable = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var modelSpace = (BlockTableRecord)tr.GetObject(
                    blockTable[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                int count = 0;
                foreach (ObjectId unused in modelSpace)
                {
                    count++;
                }

                tr.Commit();
                return count;
            }
        }

        // ─── Diagnostics ────────────────────────────────────────────────────

        /// <summary>
        /// Warn when the drawing's text style cannot render the Korean the script
        /// asks for.
        /// </summary>
        /// <remarks>
        /// An SHX style with no big font draws every Hangul character as '?'.
        /// The style is not silently replaced: text styles are part of a drawing
        /// standard, and overriding one because a label happens to be Korean
        /// would be a surprising thing for a CAD tool to do. Saying so and
        /// leaving the choice to the user is the honest behaviour.
        /// </remarks>
        private static void WarnAboutKoreanText(
            Database db, IReadOnlyList<EntityDef> entities, List<string> warnings)
        {
            bool hasNonAscii = entities.OfType<TextDef>()
                .Any(t => t.Content.Any(c => c > 0x7F));

            if (!hasNonAscii)
            {
                return;
            }

            try
            {
                using (Transaction tr = db.TransactionManager.StartTransaction())
                {
                    var style = (TextStyleTableRecord)tr.GetObject(db.Textstyle, OpenMode.ForRead);
                    string font = style.FileName ?? string.Empty;
                    bool isShx = font.EndsWith(".shx", StringComparison.OrdinalIgnoreCase);
                    bool hasBigFont = !string.IsNullOrEmpty(style.BigFontFileName);

                    if (isShx && !hasBigFont)
                    {
                        warnings.Add(
                            "현재 문자 스타일 '" + style.Name + "' 은(는) SHX 글꼴 '" + font +
                            "' 이고 큰 글꼴이 없어 한글이 '?' 로 표시됩니다. " +
                            "TTF 글꼴(예: malgun.ttf)을 쓰는 문자 스타일로 바꾸거나 큰 글꼴을 지정하세요.");
                    }

                    tr.Commit();
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                // A style we cannot inspect is not worth failing the drawing over.
            }
        }

        // ─── Helpers ────────────────────────────────────────────────────────

        private static Point3d P3(Point p) => new Point3d(p.X, p.Y, 0d);

        private static double Radians(double degrees) => degrees * Math.PI / 180d;

        private static TEntity Defaults<TEntity>(Database db, TEntity entity)
            where TEntity : Entity
        {
            entity.SetDatabaseDefaults(db);
            return entity;
        }

        private static TextHorizontalMode ToHorizontalMode(HorizontalAlign align)
        {
            switch (align)
            {
                case HorizontalAlign.Center: return TextHorizontalMode.TextCenter;
                case HorizontalAlign.Right: return TextHorizontalMode.TextRight;
                default: return TextHorizontalMode.TextLeft;
            }
        }

        private static TextVerticalMode ToVerticalMode(VerticalAlign align)
        {
            switch (align)
            {
                case VerticalAlign.Middle: return TextVerticalMode.TextVerticalMid;
                case VerticalAlign.Top: return TextVerticalMode.TextTop;
                default: return TextVerticalMode.TextBottom;
            }
        }

        private static Extents3d? TryGetExtents(Entity entity)
        {
            try
            {
                return entity.GeometricExtents;
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                // Some entities legitimately have no extents until regenerated —
                // a dimension whose block has not been built yet, for one. The
                // bounding box is a convenience, not a result.
                return null;
            }
        }

        private static Extents3d? Union(Extents3d? accumulated, Extents3d? next)
        {
            if (next == null)
            {
                return accumulated;
            }

            if (accumulated == null)
            {
                return next;
            }

            Extents3d merged = accumulated.Value;
            merged.AddExtents(next.Value);
            return merged;
        }
    }
}
