using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using System;
using System.Linq;

namespace ATKINSMEC
{
    // ZOOM A VIEW THAT WAS ONLY JUST OPENED.
    //
    // User, 2026-12-06: "when pressing show in plan when inside a sheet
    // not view, the addin doesnt zoom correctly to the right place".
    // From a plan of the right level nothing changes view, and the zoom
    // landed. From a sheet the handler sets uidoc.ActiveView to a plan and
    // zooms it at once - but Revit finishes opening that view's window
    // only AFTER the handler returns, and when it does it puts back the
    // view's own last zoom (or a zoom-to-fit), over ours.
    //
    // So a caller that has just changed the active view zooms now (it
    // costs nothing and is right when the view was already open) and asks
    // here for the same zoom again once Revit is idle - when the view's
    // window exists at its real size. Twice: the first idle can still come
    // before the window has been laid out. Each go is skipped when that
    // view is no longer the active one in the same model (the user moved
    // on), and the handler unhooks itself, even if a go throws.
    //
    // Subscribing to Idling is itself an API call: call After only from an
    // API context (an external event or a command).
    public static class ZOOMLATER
    {
        private const int Goes = 2;

        private static Document _doc;
        private static ElementId _viewId;
        private static XYZ _min;
        private static XYZ _max;
        private static int _left;
        private static bool _hooked;

        public static void After(
            UIApplication app, Document doc, ElementId viewId, XYZ min, XYZ max)
        {
            if (app == null || doc == null || viewId == null || min == null || max == null)
                return;

            _doc = doc;
            _viewId = viewId;
            _min = min;
            _max = max;
            _left = Goes;

            if (_hooked)
                return;

            try
            {
                app.Idling += OnIdling;
                _hooked = true;
            }
            catch
            {
                // no second go: the first zoom stands
            }
        }

        private static void OnIdling(object sender, IdlingEventArgs e)
        {
            UIApplication app = sender as UIApplication;

            try
            {
                _left--;

                if (app != null)
                    Zoom(app.ActiveUIDocument);
            }
            catch
            {
                // a zoom that fails is not worth a crash: stop trying
                _left = 0;
            }

            if (_left > 0)
                return;

            try
            {
                if (app != null)
                    app.Idling -= OnIdling;
            }
            catch
            {
            }

            _hooked = false;
            _doc = null;
            _viewId = null;
        }

        private static void Zoom(UIDocument uidoc)
        {
            if (uidoc == null || _doc == null || !uidoc.Document.Equals(_doc))
            {
                _left = 0;
                return;
            }

            View active = uidoc.ActiveView;

            if (active == null || active.Id != _viewId)
            {
                _left = 0;
                return;
            }

            UIView ui = uidoc.GetOpenUIViews().FirstOrDefault(v => v.ViewId == _viewId);

            if (ui != null)
                ui.ZoomAndCenterRectangle(_min, _max);
        }
    }
}
