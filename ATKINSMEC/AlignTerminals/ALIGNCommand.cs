using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using System.Collections.Generic;
using System.Linq;

namespace ATKINSMEC
{
    // Only the kinds being aligned may be picked (every kind ALIGN
    // TERMINALS knows, when none is given)
    public class ALIGNSELECTIONFILTER : ISelectionFilter
    {
        private readonly HashSet<long> _kinds;

        public ALIGNSELECTIONFILTER(IEnumerable<long> kinds = null)
        {
            _kinds = kinds == null
                ? new HashSet<long>(ALIGNTERMINALS.Kinds.Select(k => k.Id))
                : new HashSet<long>(kinds);
        }

        public bool AllowElement(Element element)
        {
            if (element == null || element.Category == null)
                return false;

            return _kinds.Contains(element.Category.Id.ToValue());
        }

        public bool AllowReference(Reference reference, XYZ position)
        {
            return false;
        }
    }

    // Fifth add-in: moves this model's air terminals - and since
    // 2026-12-21 its lights, lighting devices, electrical fixtures, fire
    // alarm devices, sprinklers and fire protection - onto their own
    // kind in a linked model, in plan and in height.
    //
    // The window is modeless, so the model stays usable while it is open,
    // a terminal can be shown in the view from the list, and picking
    // happens without the window getting in the way. Everything that
    // touches the API goes through ALIGNEVENT.
    [Transaction(TransactionMode.Manual)]
    public class ALIGNCommand : IExternalCommand
    {
        // Held so the form and its event survive the command returning
        public static ALIGNForm Form { get; set; }
        public static ALIGNEVENT Handler { get; set; }
        public static ExternalEvent Event { get; set; }

        public Result Execute(
            ExternalCommandData commandData,
            ref string message,
            ElementSet elements)
        {
            UIDocument uiDoc = commandData.Application.ActiveUIDocument;

            if (uiDoc == null || uiDoc.Document == null)
            {
                message = "Open the model with the items to align first.";

                return Result.Failed;
            }

            // A second click brings the open window forward
            if (Form != null && !Form.IsDisposed)
            {
                Form.Activate();

                return Result.Succeeded;
            }

            Handler = new ALIGNEVENT();
            Event = ExternalEvent.Create(Handler);

            Form = new ALIGNForm(uiDoc.Document, Handler, Event);
            Handler.Form = Form;

            // The window's model: nothing is done in any other (SAMEDOC)
            Handler.Home = uiDoc.Document;
            Handler.HomeTitle = uiDoc.Document.Title;

            Form.Show();

            return Result.Succeeded;
        }
    }
}
