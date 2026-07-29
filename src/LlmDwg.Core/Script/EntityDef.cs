using System;
using System.Collections.Generic;

namespace LlmDwg.Core.Script
{
    /// <summary>What kind of geometry an <see cref="EntityDef"/> describes.</summary>
    public enum EntityKind
    {
        Line,
        Circle,
        Arc,
        Rect,
        Polyline,
        Donut,
        Solid,
        Text,
        Dimension,
    }

    public enum HorizontalAlign
    {
        Left,
        Center,
        Right,
    }

    public enum VerticalAlign
    {
        Bottom,
        Middle,
        Top,
    }

    public enum DimensionKind
    {
        /// <summary>hdim — measures the horizontal component of the span.</summary>
        Horizontal,

        /// <summary>ldim — measures the vertical component of the span.</summary>
        Vertical,

        /// <summary>adim — measures the true distance, dimension line parallel to it.</summary>
        Aligned,
    }

    /// <summary>
    /// Resolved geometry, one step removed from both the script text and the
    /// output format.
    /// </summary>
    /// <remarks>
    /// Every expression has already been evaluated by the time an
    /// <see cref="EntityDef"/> exists: these carry plain numbers, no variables.
    /// That is the seam esc_dwg used to swap DXF writers, and the same seam
    /// llmdwg uses to emit AutoCAD entities instead — the parser never learns
    /// which backend is downstream.
    /// </remarks>
    public abstract class EntityDef
    {
        public abstract EntityKind Kind { get; }
    }

    public sealed class LineDef : EntityDef
    {
        public LineDef(Point start, Point end)
        {
            Start = start;
            End = end;
        }

        public override EntityKind Kind => EntityKind.Line;

        public Point Start { get; }

        public Point End { get; }
    }

    public sealed class CircleDef : EntityDef
    {
        public CircleDef(Point center, double radius)
        {
            Center = center;
            Radius = radius;
        }

        public override EntityKind Kind => EntityKind.Circle;

        public Point Center { get; }

        public double Radius { get; }
    }

    public sealed class ArcDef : EntityDef
    {
        public ArcDef(Point center, double radius, double startAngle, double endAngle)
        {
            Center = center;
            Radius = radius;
            StartAngle = startAngle;
            EndAngle = endAngle;
        }

        public override EntityKind Kind => EntityKind.Arc;

        public Point Center { get; }

        public double Radius { get; }

        /// <summary>Degrees, counter-clockwise from +X. The CAD backend converts to radians.</summary>
        public double StartAngle { get; }

        /// <summary>Degrees, counter-clockwise from +X. The CAD backend converts to radians.</summary>
        public double EndAngle { get; }
    }

    public sealed class RectDef : EntityDef
    {
        public RectDef(Point p1, Point p2)
        {
            P1 = p1;
            P2 = p2;
        }

        public override EntityKind Kind => EntityKind.Rect;

        public Point P1 { get; }

        public Point P2 { get; }
    }

    public sealed class PolylineDef : EntityDef
    {
        public PolylineDef(IReadOnlyList<Point> points, bool closed)
        {
            Points = points;
            Closed = closed;
        }

        public override EntityKind Kind => EntityKind.Polyline;

        public IReadOnlyList<Point> Points { get; }

        /// <summary>
        /// True for <c>polygon</c>, false for <c>pline</c>. A closed outline is a
        /// single object that can be hatched, area-measured and selected in one
        /// pick — which is most of what a structural cross-section is made of.
        /// </summary>
        public bool Closed { get; }
    }

    public sealed class DonutDef : EntityDef
    {
        public DonutDef(Point center, double innerDiameter, double outerDiameter)
        {
            Center = center;
            InnerDiameter = innerDiameter;
            OuterDiameter = outerDiameter;
        }

        public override EntityKind Kind => EntityKind.Donut;

        public Point Center { get; }

        /// <summary>Diameter, not radius.</summary>
        public double InnerDiameter { get; }

        /// <summary>Diameter, not radius. Always greater than <see cref="InnerDiameter"/>.</summary>
        public double OuterDiameter { get; }
    }

    public sealed class SolidDef : EntityDef
    {
        public SolidDef(IReadOnlyList<Point> points)
        {
            Points = points;
        }

        public override EntityKind Kind => EntityKind.Solid;

        /// <summary>Three points (triangle) or four (quadrilateral), in outline order.</summary>
        public IReadOnlyList<Point> Points { get; }
    }

    public sealed class TextDef : EntityDef
    {
        public TextDef(Point position, double height, string content,
                       HorizontalAlign horizontal, VerticalAlign vertical)
        {
            Position = position;
            Height = height;
            Content = content;
            Horizontal = horizontal;
            Vertical = vertical;
        }

        public override EntityKind Kind => EntityKind.Text;

        public Point Position { get; }

        public double Height { get; }

        public string Content { get; }

        public HorizontalAlign Horizontal { get; }

        public VerticalAlign Vertical { get; }
    }

    public sealed class DimensionDef : EntityDef
    {
        public DimensionDef(DimensionKind dimension, Point p1, Point p2, double offset)
        {
            Dimension = dimension;
            P1 = p1;
            P2 = p2;
            Offset = offset;
        }

        public override EntityKind Kind => EntityKind.Dimension;

        public DimensionKind Dimension { get; }

        public Point P1 { get; }

        public Point P2 { get; }

        /// <summary>
        /// Where the dimension line sits, measured from <see cref="P1"/> — a
        /// distance, not a coordinate. Sign convention depends on
        /// <see cref="Dimension"/>; see the grammar spec.
        /// </summary>
        public double Offset { get; }

        /// <summary>True distance between the measured points, regardless of kind.</summary>
        public double Span =>
            Math.Sqrt(((P2.X - P1.X) * (P2.X - P1.X)) + ((P2.Y - P1.Y) * (P2.Y - P1.Y)));

        /// <summary>
        /// Text height for this dimension: 4% of what it measures, never below 1.
        /// </summary>
        /// <remarks>
        /// The grammar deliberately gives hdim/ldim/adim no height argument —
        /// sizing each dimension from its own span keeps annotation legible
        /// whether the drawing is 10 units across or 100,000, and is one less
        /// number for a model to get wrong. Same formula as esc_dwg's
        /// <c>dimTextHeight</c>, kept here rather than in the backend so both a
        /// DXF writer and the AutoCAD generator produce identically sized
        /// dimensions.
        /// </remarks>
        public double TextHeight => Math.Max(Span * 0.04, 1d);
    }
}
