using Erupt.Interaction;

namespace Erupt.App.Guide
{
    /// <summary>Where the guide is: the one thing the user is asked to do next, or what they are waiting for.</summary>
    public enum GuideStep
    {
        /// <summary>Nothing to guide: the scene has no robot MoveIt plans for.</summary>
        Unavailable,
        /// <summary>Point at the ball on the robot's hand and select it.</summary>
        SelectHand,
        /// <summary>Press Set Start on the hand's menu.</summary>
        SetStart,
        /// <summary>Drag the hand to where the robot should go.</summary>
        MoveHand,
        /// <summary>Press Set Goal on the hand's menu.</summary>
        SetGoal,
        /// <summary>Press Plan on the hand's menu.</summary>
        Plan,
        /// <summary>The planner is working; nothing to do.</summary>
        Planning,
        /// <summary>The menu the next button is on was put away: bring it back.</summary>
        ShowMenu,
        /// <summary>The motion is planned and its preview plays: the tour is over.</summary>
        Done,
        /// <summary>The demonstration is starting over; nothing to do.</summary>
        Restarting
    }

    /// <summary>What the guide points at for a step.</summary>
    public enum GuideTarget
    {
        None,
        /// <summary>The handle on the robot's end effector.</summary>
        Hand,
        /// <summary>A button of the menu on the selection (<see cref="GuideText.Verb"/>).</summary>
        MenuButton,
        /// <summary>The tab that brings a menu back.</summary>
        MenuTab
    }

    /// <summary>
    /// What the app's state says, as far as the guide cares. The guide's step is a function of
    /// this and nothing else: it counts no button presses, so a user who does things in another
    /// order, undoes one or starts again is always shown the step they are really at.
    /// </summary>
    public struct GuideSignals
    {
        /// <summary>There is a robot and MoveIt plans for it.</summary>
        public bool Available;
        /// <summary>The robot's end effector is the selection.</summary>
        public bool HandSelected;
        /// <summary>The menu on the selection is put away.</summary>
        public bool MenuMinimised;
        public bool HasStart;
        public bool HasGoal;
        /// <summary>The goal is somewhere else than the start.</summary>
        public bool GoalDiffers;
        /// <summary>The hand has been moved, and let go, since the start was set (or since a plan to where it was failed).</summary>
        public bool HandMoved;
        /// <summary>A plan request is waiting for its answer.</summary>
        public bool Planning;
        /// <summary>The planner found no way to the goal as it is.</summary>
        public bool PlanFailed;
        /// <summary>There is a plan from the start to the goal as they are now.</summary>
        public bool HasPlan;
        /// <summary>The demonstration is being started over.</summary>
        public bool Restarting;
        /// <summary>The ROS side has been out of reach for a while: nothing can be planned or run.</summary>
        public bool Offline;

        /// <summary>A goal a plan can be asked for: set, away from the start, and not one the planner has just failed on.</summary>
        public bool GoalUsable => HasGoal && GoalDiffers && !PlanFailed;
    }

    /// <summary>What the card shows for a step.</summary>
    public struct GuideText
    {
        /// <summary>Which of the <see cref="GuideSteps.Count"/> numbered steps this belongs to; 0 for none.</summary>
        public int Number;
        public string Title;
        public string Body;
        /// <summary>The name of the control to use ("TRIGGER"), or null when the step needs none.</summary>
        public string Key;
        /// <summary>What to do with it.</summary>
        public string How;
        /// <summary>A second explanation for someone who has not managed after a while; null when there is none.</summary>
        public string Hint;
        /// <summary>Something that went wrong and belongs to this step; null when nothing did.</summary>
        public string Notice;
        public GuideTarget Target;
        /// <summary>The verb of the menu button to point at, for <see cref="GuideTarget.MenuButton"/>.</summary>
        public string Verb;
        /// <summary>The user is waiting for the app, not the other way round: no hint, no help line.</summary>
        public bool Waiting;
    }

    /// <summary>
    /// The guided tour through one planned motion: select the hand, set the start, move the
    /// hand, set the goal, plan. It ends when the plan is there and its preview plays; running
    /// the plan on the robot is not part of it. <see cref="Resolve"/> says which step the app's state
    /// amounts to and <see cref="Describe"/> what the card says for it. Both are pure, so the
    /// whole tour is tested without a scene.
    /// </summary>
    public static class GuideSteps
    {
        /// <summary>The numbered steps the card counts ("Step 3 of 5").</summary>
        public const int Count = 5;

        /// <summary>What the card says, on every step, while the ROS side is out of reach.</summary>
        public const string OfflineNotice = "Not connected to the robot's computer. Planning has to wait for it.";

        /// <summary>The help line a step gets when the hint has not helped either.</summary>
        public const string HelpLine = "Stuck? Ask the demonstration administrator.";

        public static GuideStep Resolve(in GuideSignals s)
        {
            if (!s.Available) return GuideStep.Unavailable;
            if (s.Restarting) return GuideStep.Restarting;
            if (s.Planning) return GuideStep.Planning;
            // A plan for the start and the goal as they are: the tour is over. A new start or a
            // new goal makes the plan an old one, and the tour goes on from there.
            if (s.HasPlan) return GuideStep.Done;
            // Dragging the hand needs no selection and no menu, so it comes before both.
            if (s.HasStart && !s.GoalUsable && !s.HandMoved) return GuideStep.MoveHand;
            if (!s.HandSelected) return GuideStep.SelectHand;
            if (s.MenuMinimised) return GuideStep.ShowMenu;
            if (!s.HasStart) return GuideStep.SetStart;
            return s.GoalUsable ? GuideStep.Plan : GuideStep.SetGoal;
        }

        /// <summary>The numbered step a state belongs to: selecting something again, or bringing a menu back, counts as the step it serves.</summary>
        public static int NumberOf(GuideStep step, in GuideSignals s)
        {
            switch (step)
            {
                case GuideStep.SetStart: return 2;
                case GuideStep.MoveHand: return 3;
                case GuideStep.SetGoal: return 4;
                case GuideStep.Plan:
                case GuideStep.Planning:
                case GuideStep.Done: return 5;
                case GuideStep.SelectHand:
                    return !s.HasStart ? 1 : s.GoalUsable ? 5 : 4;
                case GuideStep.ShowMenu:
                    return !s.HasStart ? 2 : s.GoalUsable ? 5 : 4;
                default: return 0;
            }
        }

        /// <summary>The card's text for a step, in the words of the input the user has in their hands.</summary>
        public static GuideText Describe(GuideStep step, in GuideSignals s, Modality modality)
        {
            var text = new GuideText { Number = NumberOf(step, s) };
            switch (step)
            {
                case GuideStep.SelectHand:
                    text.Title = "Select the robot's hand";
                    text.Body = !s.HasStart
                        ? "You are going to plan a motion for this robot. Start at its hand: point at the ball on it."
                        : "The next button is on the hand's menu. Point at the ball on the robot's hand to get it back.";
                    Select(ref text, modality);
                    text.Hint = PointingHint(modality, "the ball");
                    text.Target = GuideTarget.Hand;
                    break;

                case GuideStep.SetStart:
                    text.Title = "Press Set Start";
                    text.Body = "This menu belongs to the hand. Set Start marks where the motion begins: a green copy of the robot stays there.";
                    Press(ref text, modality, "set-start");
                    break;

                case GuideStep.MoveHand:
                    text.Title = s.PlanFailed ? "Try another place" : "Move the hand";
                    text.Body = "Take the ball and carry the hand to where the robot should end up. The robot follows. Then let go.";
                    Hold(ref text, modality);
                    text.Hint = HoldingHint(modality);
                    text.Notice = s.PlanFailed ? "The planner found no way to that place." : null;
                    text.Target = GuideTarget.Hand;
                    break;

                case GuideStep.SetGoal:
                    text.Title = "Press Set Goal";
                    text.Body = "Set Goal marks where the motion ends: an orange copy of the robot stays there.";
                    Press(ref text, modality, "set-goal");
                    break;

                case GuideStep.Plan:
                    text.Title = "Press Plan";
                    text.Body = "The planner now looks for a way from the green copy to the orange one that hits nothing.";
                    Press(ref text, modality, "plan");
                    break;

                case GuideStep.Planning:
                    text.Title = "Planning";
                    text.Body = "The planner is looking for a way. This takes a moment.";
                    text.Waiting = true;
                    break;

                case GuideStep.ShowMenu:
                    text.Title = "Bring the menu back";
                    text.Body = "The menu with the next button is put away. Press Show menu to get it back.";
                    Select(ref text, modality);
                    text.Hint = PointingHint(modality, "Show menu");
                    text.Target = GuideTarget.MenuTab;
                    break;

                case GuideStep.Done:
                    text.Title = "Done";
                    text.Body = "You planned a motion for the robot. The blue copy shows the way the planner found, over and over.";
                    text.Waiting = true;
                    break;

                case GuideStep.Restarting:
                    text.Title = "Starting over";
                    text.Body = "The robot goes back to where it began. One moment.";
                    text.Waiting = true;
                    break;
            }
            // Without the ROS side nothing after the start can work, and the user should not
            // have to find that out from a plan that never comes.
            if (s.Offline && step != GuideStep.Restarting && step != GuideStep.Unavailable && step != GuideStep.Done)
                text.Notice = OfflineNotice;
            return text;
        }

        // ---- the words for the input in use ---------------------------------------------------------

        private static void Press(ref GuideText text, Modality modality, string verb)
        {
            Select(ref text, modality);
            text.Hint = PointingHint(modality, "the button");
            text.Target = GuideTarget.MenuButton;
            text.Verb = verb;
        }

        private static void Select(ref GuideText text, Modality modality)
        {
            switch (modality)
            {
                case Modality.Mouse:
                    text.Key = "LEFT CLICK";
                    text.How = "Click it with the left mouse button.";
                    break;
                case Modality.Hand:
                case Modality.GazePinch:
                    text.Key = "PINCH";
                    text.How = "Point at it and pinch thumb and index finger.";
                    break;
                default:
                    text.Key = "TRIGGER";
                    text.How = "Point at it and pull with your index finger.";
                    break;
            }
        }

        private static void Hold(ref GuideText text, Modality modality)
        {
            switch (modality)
            {
                case Modality.Mouse:
                    text.Key = "RIGHT BUTTON";
                    text.How = "Hold it on the ball and drag.";
                    break;
                case Modality.Hand:
                case Modality.GazePinch:
                    text.Key = "PINCH";
                    text.How = "Point at the ball, pinch, and keep pinching as you move.";
                    break;
                default:
                    text.Key = "GRIP";
                    text.How = "Point at the ball, squeeze with your middle finger, and keep squeezing as you move.";
                    break;
            }
        }

        private static string PointingHint(Modality modality, string what)
        {
            switch (modality)
            {
                case Modality.Mouse: return $"Put the pointer on {what} first.";
                case Modality.Hand:
                case Modality.GazePinch: return $"A ray leaves your hand. Put its end on {what}, then pinch.";
                default: return $"Hold the controller like a flashlight: a ray shines out of its front. Put the ray on {what}, then pull.";
            }
        }

        private static string HoldingHint(Modality modality)
        {
            switch (modality)
            {
                case Modality.Mouse: return "The pointer has to be on the ball when you press the right button.";
                case Modality.Hand:
                case Modality.GazePinch: return "The ray has to be on the ball before you pinch. Move at least a hand's width.";
                default: return "The ray has to be on the ball before you squeeze. Move at least a hand's width.";
            }
        }
    }
}
