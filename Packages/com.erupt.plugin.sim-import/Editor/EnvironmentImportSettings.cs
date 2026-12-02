using System;
using System.IO;

namespace Erupt.Plugins.SimImport.Editor
{
    /// <summary>What to do with one body of the bundle, where it differs from what the bundle says.</summary>
    [Serializable]
    public class BodyChoice
    {
        public string id = "";
        /// <summary>static | movable | ground | skip; empty = the bundle's role.</summary>
        public string role = "";
        /// <summary>Send it to the planning scene: default (fixed and loose bodies yes, the ground no), yes or no.</summary>
        public PublishChoice publish = PublishChoice.Default;
    }

    public enum PublishChoice
    {
        Default = 0,
        Yes = 1,
        No = 2,
    }

    /// <summary>Which ERUPT robot stands in for one arm of a simulator robot.</summary>
    [Serializable]
    public class RobotChoice
    {
        /// <summary>The simulator robot's name in the bundle.</summary>
        public string robot = "";
        /// <summary>The arm of it (the bundle names them); empty = its first arm.</summary>
        public string arm = "";
        /// <summary>Asset path of the ERUPT robot prefab (one with a RobotInstance on its root); empty = place none.</summary>
        public string prefabPath = "";
        /// <summary>The simulator link the ERUPT robot is aligned with; empty = the arm's base link.</summary>
        public string simLink = "";
        /// <summary>The ERUPT robot's link that goes there; empty = its profile's base link.</summary>
        public string robotLink = "";
        /// <summary>Turn about the base's vertical on top of the simulator's pose, for a robot whose base frame is turned against the simulator model's.</summary>
        public float yawOffsetDegrees;
        /// <summary>Id and ROS namespace in the scene; empty = none for a single robot, <c>robot1</c>, <c>robot2</c>, … for several.</summary>
        public string id = "";
    }

    /// <summary>
    /// The input of an environment import. Saved next to the imported environment as
    /// <c>&lt;Name&gt;.import.json</c>, so the choices made in the window are there when the
    /// environment is converted and imported again.
    /// </summary>
    [Serializable]
    public class EnvironmentImportSettings
    {
        /// <summary>The bundle folder (the converter's output).</summary>
        public string bundlePath = "";
        /// <summary>Name of the environment and of its folder, prefab and scene; empty = the bundle's name.</summary>
        public string name = "";
        /// <summary>The environment's own folder is created under this one.</summary>
        public string outputFolder = "Assets/Environments";

        public BodyChoice[] bodies = Array.Empty<BodyChoice>();
        /// <summary>Send the ground to the planning scene too. Off by default: a robot that stands on a published floor starts in collision with it.</summary>
        public bool publishGround;
        /// <summary>Keep what a simulator robot has besides its arms (a mobile base, a stand) as scenery.</summary>
        public bool keepRobotBases = true;
        /// <summary>Longest side textures are imported at.</summary>
        public int maxTextureSize = 2048;

        /// <summary>Also make a scene: a copy of the template with the environment and the robots in it.</summary>
        public bool makeScene;
        /// <summary>Asset path of the scene to write; empty = <c>Assets/Scenes/&lt;Name&gt;.unity</c>.</summary>
        public string scenePath = "";
        /// <summary>Asset path of the scene to copy; empty = the Starter Scene sample of the ERUPT core package.</summary>
        public string templateScenePath = "";
        /// <summary>Root objects of the template that the environment replaces.</summary>
        public string[] removeFromTemplate = { "Table", "Floor" };
        public RobotChoice[] robots = Array.Empty<RobotChoice>();
        /// <summary>Put a plain column under a robot whose base hangs in the air (a simulator's mounting column is part of its robot and is not imported).</summary>
        public bool addPedestals = true;

        public string ResolvedName(EnvironmentBundle bundle)
        {
            string chosen = !string.IsNullOrWhiteSpace(name) ? name.Trim() : bundle != null ? bundle.name : "";
            if (string.IsNullOrWhiteSpace(chosen) && !string.IsNullOrEmpty(bundlePath))
                chosen = Path.GetFileName(bundlePath.TrimEnd('/', '\\'));
            return SafeName(string.IsNullOrWhiteSpace(chosen) ? "Environment" : chosen);
        }

        public BodyChoice ChoiceFor(string id)
        {
            foreach (BodyChoice choice in bodies)
                if (choice.id == id) return choice;
            return null;
        }

        /// <summary>A name that is safe as a file name on every platform.</summary>
        public static string SafeName(string text)
        {
            var name = new System.Text.StringBuilder();
            foreach (char c in text.Trim())
                name.Append(char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == ' ' || c == '.' ? c : '_');
            string cleaned = name.ToString().Trim(' ', '.');
            return cleaned.Length == 0 ? "Environment" : cleaned;
        }
    }
}
