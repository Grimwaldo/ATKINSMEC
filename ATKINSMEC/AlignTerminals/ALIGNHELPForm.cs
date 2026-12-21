using System;
using System.Drawing;
using System.Windows.Forms;

namespace ATKINSMEC
{
    public partial class ALIGNHELPForm : System.Windows.Forms.Form
    {
        public ALIGNHELPForm()
        {
            InitializeComponent();

            FORMSIZE.Remember(this);
        }

        private void ALIGNHELPForm_Load(object sender, EventArgs e)
        {
            rtbHelp.Clear();

            Heading("What it does");
            Body(
                "Moves things in this model onto the same things in a " +
                "linked model, so they sit exactly where the architect's " +
                "or interior designer's plans put them - across the plan, " +
                "and at the same height.");
            Body(
                "It aligns air terminals, lighting fixtures, lighting " +
                "devices (switches), electrical fixtures (sockets), fire " +
                "alarm devices, sprinklers and fire protection. Each is " +
                "only ever matched to its own kind: a light goes to a " +
                "light, never to the smoke detector beside it.");
            Body(
                "Nothing else is touched. Ducts and pipes are not moved " +
                "with what is on them - see \"Joined to a duct or pipe\" " +
                "below.");

            Heading("1.  Choose the linked models");
            Body(
                "Every loaded link is listed. Ticking one that holds none " +
                "of the kinds does no harm; it simply contributes " +
                "nothing.");

            Heading("2.  What to move");
            Body(
                "Tick the kinds to align; each shows how many this model " +
                "has. Then every one of them, or only ones you pick. " +
                "Picking is the safer way in: try a handful in one room " +
                "first, see what the moves look like, then widen it.");
            Body(
                "If some were already selected in Revit when you pressed " +
                "the button, their kinds are ticked and the second option " +
                "is ready to use.");
            Body(
                "\"Pick them in the model\" hands control back to Revit " +
                "so you can select. The window stays open throughout. " +
                "Only the ticked kinds can be picked; press Escape to " +
                "keep the previous selection.");

            Heading("3.  How matching works");
            Body(
                "Each one here is paired with the nearest of its kind in " +
                "the ticked links. \"Look no further away than\" is " +
                "measured on plan: the height in the MEP model is often " +
                "the thing that is wrong, so a diffuser 1 m off and " +
                "1.2 m low is still within 1500 mm.");
            Body(
                "\"Up or down no more than\" keeps a match on its own " +
                "floor. On typical floors everything stacks exactly, and " +
                "measured on plan alone a terminal would be just as near " +
                "the diffuser straight above it. 2000 mm is less than any " +
                "storey; 0 turns the limit off.");
            Body(
                "Among the ones in reach, the nearest counting height as " +
                "well wins. So a socket at 300 and another at 1100 " +
                "straight above it each go to the one at their own " +
                "height.");
            Body(
                "Each linked one is claimed once. Without that, two here " +
                "near the same diffuser would both be dragged onto it and " +
                "end up stacked.");
            Body(
                "\"Match against\" narrows what may pair with what. Any " +
                "of the same kind is the loosest; the same family, or the " +
                "same family and type, is safer where supply and extract " +
                "diffusers, or two kinds of light, sit close together.");
            Body(
                "Untick \"Take the height from the linked one\" to " +
                "shift things across the plan while leaving their heights " +
                "exactly as they are.");

            Heading("Wall-mounted items");
            Body(
                "One hosted on a wall face (a face-based socket on the " +
                "linked wall) slides along that wall - sideways and up or " +
                "down - and keeps its host. If the linked one stands off " +
                "that wall (another wall, or a thicker finish), it stays " +
                "on its own wall and the Note says how far off the linked " +
                "one is. It is never rehosted.");
            Body(
                "One with no host goes exactly onto the linked one's " +
                "point, height included.");

            Heading("Turn to match");
            Body(
                "The Turn column says how far each one would turn to face " +
                "the way the linked one does - a linear light lying the " +
                "other way, or a device moved onto another wall. Tick " +
                "\"Turn to match\" to turn them as they move.");
            Body(
                "It is off by default: two different families are often " +
                "drawn facing different ways, so a round downlight can " +
                "read 90 degrees when nothing is wrong. Look at the Turn " +
                "column first. Something held to a wall is never turned.");

            Heading("Strip lights");
            Body(
                "A light drawn as a line moves by its middle and keeps " +
                "its own length. The Note says when the linked one is a " +
                "different length.");

            Heading("Joined to a duct or pipe");
            Body(
                "A terminal on its duct, or a sprinkler on its drop, drags " +
                "that duct or pipe when it moves - a drop ends up " +
                "slanted. Those rows are amber and left unticked, so they " +
                "move only if you tick them. After a move the model is " +
                "read again, and the Note says if the joint came off.");

            Heading("4.  Find matches");
            Body(
                "Reads both models and works out what would move. " +
                "Nothing is changed at this point.");

            Heading("5.  Check before aligning");
            Body(
                "The window is modeless, so the model stays usable while " +
                "it is open. Press Show on any row and that one is " +
                "selected and brought into view - the quickest way to " +
                "judge whether a match is right before moving anything.");
            Body(
                "The table lists the largest moves first, because those " +
                "are the ones worth looking at. A move of a metre or more " +
                "usually means it matched the wrong one - untick it, or " +
                "lower the search distance and look again.");
            Body(
                "Rows in red cannot be aligned. The Note says why: " +
                "nothing of its kind was near enough, it has no insertion " +
                "point, or it is part of another family and moves with " +
                "that.");
            Body(
                "Untick anything you would rather leave alone. Selecting " +
                "several rows first makes Tick all and Untick all apply " +
                "to just those.");

            Heading("6.  Align");
            Body(
                "Moves everything ticked, in one go. It is a single undo " +
                "step - one Ctrl+Z puts everything back.");

            Heading("Held by a ceiling");
            Body(
                "One hosted on a ceiling takes its height from that " +
                "ceiling, so it moves across the plan but not up or " +
                "down. The Note says so, and how far the linked one is " +
                "above or below.");
            Body(
                "To change their height, move the ceiling they are hosted " +
                "on, or rehost them. This add-in does not do that: " +
                "rehosting silently changes which room something belongs " +
                "to, which is too much to do to a model without being " +
                "asked.");

            Heading("Worth knowing");
            Body(
                "The linked model is read through its own placement, so a " +
                "link that is rotated or moved from the origin is handled " +
                "correctly.");
            Body(
                "Aligned rows turn green and read \"moved\", so a second " +
                "pass over a long list is easy to follow.");
            Body(
                "Run it again after aligning and the moves should all " +
                "read zero. If they do not, something is pairing " +
                "differently each time, which points to two competing " +
                "for the same linked one.");

            rtbHelp.SelectionStart = 0;
            rtbHelp.ScrollToCaret();
        }

        private void Heading(string text)
        {
            rtbHelp.SelectionFont = new Font(
                rtbHelp.Font.FontFamily,
                rtbHelp.Font.Size + 1.5f,
                FontStyle.Bold);

            rtbHelp.SelectionColor = Color.FromArgb(0, 70, 130);

            rtbHelp.AppendText(
                (rtbHelp.TextLength == 0 ? string.Empty : Environment.NewLine) +
                text + Environment.NewLine);
        }

        private void Body(string text)
        {
            rtbHelp.SelectionFont = new Font(
                rtbHelp.Font.FontFamily,
                rtbHelp.Font.Size,
                FontStyle.Regular);

            rtbHelp.SelectionColor = Color.FromArgb(30, 30, 30);

            rtbHelp.AppendText(
                text + Environment.NewLine + Environment.NewLine);
        }
    }
}
