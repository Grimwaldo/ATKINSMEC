using Autodesk.Revit.DB;
using System.Collections.Generic;

namespace ATKINSMEC
{
    // Linked models whose grids show here (user, 2026-12-15: "an option
    // for turning off grids in the linked models"). A grid is showing
    // when it sits on an open workset of its link; "Put the grids right"
    // closes that workset (QAGRIDHIDEFIX), which hides the grids in every
    // view and every placement of the link - not per view template: the
    // API cannot reach a link's category ticks in a template. See
    // QAGRIDHIDE for why, and for what may be closed.
    //
    // Off until ticked (IQAOPTIONAL): most models want linked grids.
    // Model-wide, like the comparison check: no view, no sheet.
    public class QAGRIDHIDECHECK : IQACHECK, IQAOPTIONAL
    {
        public string Group
        {
            get { return QAGROUPS.Grids; }
        }

        public string Name
        {
            get { return "Linked models' grids showing"; }
        }

        public string Explanation
        {
            get
            {
                return "Lists linked models whose grids show. Put the " +
                       "grids right closes the link's workset holding " +
                       "them: hidden in every view, with any levels on " +
                       "it. Revit clears Undo; Manage Links > Manage " +
                       "Worksets opens it again.";
            }
        }

        public List<QAFinding> Run(
            Document doc, QACONTEXT context, QASETTINGS settings)
        {
            var findings = new List<QAFinding>();

            foreach (QAGRIDHIDEFIX.Linked link in QAGRIDHIDEFIX.Read(doc))
            {
                QAGRIDHIDE.Plan plan = link.Plan;

                if (plan.Verdict == QAGRIDHIDE.Verdict.Hidden)
                    continue;

                bool closable = plan.Verdict == QAGRIDHIDE.Verdict.Hide;

                findings.Add(new QAFinding
                {
                    Check = Name,
                    Severity = closable ? QASeverity.Issue : QASeverity.Warning,
                    // Show picks the link's first placement
                    ElementId = link.InstanceId,
                    Element = "Link " + link.Name,
                    Problem = QAGRIDHIDE.Problem(plan),
                    Value = QAGRIDHIDE.Value(plan),
                    FixKind = closable ? QAGRIDHIDEFIX.Kind : null,
                    FixData = link.TypeId.ToString()
                });
            }

            return findings;
        }
    }
}
