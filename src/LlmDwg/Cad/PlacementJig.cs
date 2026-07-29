using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace LlmDwg.Cad
{
    /// <summary>
    /// Drags built geometry under the cursor until the user picks where it goes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Scripts draw around their own origin, which is the right thing for a
    /// reusable template and the wrong thing for someone with a drawing already
    /// open. Placing by cursor is what makes the result feel like it came from
    /// AutoCAD rather than from a file import.
    /// </para>
    /// <para>
    /// The preview leaves out dimensions. A dimension renders from a block that
    /// AutoCAD builds when the entity enters a database, and these have not
    /// entered one yet — so there is nothing to draw. They appear, correctly
    /// placed, the moment the geometry is committed.
    /// </para>
    /// </remarks>
    internal sealed class PlacementJig : DrawJig
    {
        private readonly Entity[] _preview;
        private Point3d _position;
        private bool _sampled;

        private PlacementJig(IReadOnlyList<Entity> entities)
        {
            // Dimensions cannot render before they belong to a database; see the
            // class remarks. Everything else previews as drawn.
            _preview = entities.Where(e => !(e is Dimension)).ToArray();
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var options = new JigPromptPointOptions("\n삽입점 지정")
            {
                UserInputControls = UserInputControls.Accept3dCoordinates |
                                    UserInputControls.NullResponseAccepted |
                                    UserInputControls.NoNegativeResponseAccepted,
            };

            PromptPointResult result = prompts.AcquirePoint(options);

            if (result.Status == PromptStatus.Cancel || result.Status == PromptStatus.Error)
            {
                return SamplerStatus.Cancel;
            }

            if (_sampled && result.Value.IsEqualTo(_position))
            {
                // Telling AutoCAD nothing moved is what keeps the drag smooth;
                // returning OK every sample forces a redraw per mouse event.
                return SamplerStatus.NoChange;
            }

            _position = result.Value;
            _sampled = true;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            // One model transform for the whole set, rather than cloning and
            // transforming every entity on every frame.
            draw.Geometry.PushModelTransform(Matrix3d.Displacement(_position.GetAsVector()));
            try
            {
                foreach (Entity entity in _preview)
                {
                    draw.Geometry.Draw(entity);
                }
            }
            finally
            {
                draw.Geometry.PopModelTransform();
            }

            return true;
        }

        /// <summary>
        /// Ask the user where the geometry goes and move it there.
        /// </summary>
        /// <remarks>
        /// Enter leaves it at the origin, which is where the script drew it —
        /// so the old behaviour is one keystroke away rather than a setting.
        /// </remarks>
        /// <returns>
        /// False if the user cancelled — in which case the entities are
        /// untouched and the caller must dispose them without committing.
        /// </returns>
        public static bool Place(Editor editor, IReadOnlyList<Entity> entities)
        {
            if (entities.Count == 0 || !DrawSettings.PickInsertionPoint)
            {
                return true;
            }

            var jig = new PlacementJig(entities);
            PromptResult result;
            try
            {
                result = editor.Drag(jig);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                // No graphics to drag in — accoreconsole, for one. Leave the
                // geometry where the script put it rather than failing the draw.
                return true;
            }

            switch (result.Status)
            {
                case PromptStatus.OK:
                    CadGenerator.Move(entities, jig._position.GetAsVector());
                    return true;

                // Enter: accept the origin.
                case PromptStatus.None:
                    return true;

                default:
                    return false;
            }
        }
    }
}
