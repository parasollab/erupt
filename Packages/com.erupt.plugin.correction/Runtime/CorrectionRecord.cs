using System;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace Erupt.Plugins.Correction
{
    /// <summary>
    /// A correction as a JSON document: the rollout as it was recorded and as the user left it.
    /// Units and frames are the rollout file's (metres and radians; robot base frame,
    /// right-handed, z up; poses <c>[x, y, z, qw, qx, qy, qz]</c>), so a correction reads beside
    /// the recording it corrects. The layout is in <c>Documentation~/corrections.md</c>.
    /// </summary>
    public static class CorrectionRecord
    {
        public const string Format = "erupt-correction";
        public const int Version = 1;

        private const string Conventions =
            "metres, radians; robot base frame, right-handed, z up; quaternions [w, x, y, z]; " +
            "poses [x, y, z, qw, qx, qy, qz]; one row per step";

        /// <summary>A name for the file of a correction saved at <paramref name="savedAt"/>: the rollout's id and the time.</summary>
        public static string FileName(Rollout rollout, DateTime savedAt)
        {
            var name = new StringBuilder();
            foreach (char c in rollout.DisplayName)
                name.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' ? c : '_');
            return $"{name}__{savedAt.ToUniversalTime():yyyyMMdd'T'HHmmss'Z'}.json";
        }

        /// <summary>The correction of a session's rollout, as JSON.</summary>
        public static string ToJson(CorrectionSession session, DateTime savedAt)
        {
            RolloutTracks tracks = session.Tracks ?? throw new InvalidOperationException("The session has no rollout.");
            Rollout rollout = tracks.Rollout;
            var json = new StringBuilder(64 * 1024);

            json.Append('{');
            Member(json, "format", Format).Append(',');
            json.Append("\"version\":").Append(Version).Append(',');
            Member(json, "saved_at", Stamp(savedAt)).Append(',');
            Member(json, "conventions", Conventions).Append(',');

            json.Append("\"rollout\":{");
            Member(json, "id", rollout.id).Append(',');
            Member(json, "task", rollout.task).Append(',');
            Member(json, "prompt", rollout.prompt).Append(',');
            Member(json, "note", rollout.note).Append(',');
            Member(json, "source", rollout.source).Append("},");

            json.Append("\"robot\":{");
            Member(json, "id", session.Robot.Id).Append(',');
            json.Append("\"joint_names\":[");
            for (int j = 0; j < rollout.jointNames.Length; j++)
            {
                if (j > 0) json.Append(',');
                Text(json, rollout.jointNames[j]);
            }
            json.Append("]},");

            json.Append("\"rate_hz\":");
            Number(json, tracks.RateHz).Append(',');
            json.Append("\"steps\":").Append(tracks.Steps).Append(',');

            json.Append("\"takes\":[");
            for (int k = 0; k < session.Takes.Count; k++)
            {
                Take take = session.Takes[k];
                if (k > 0) json.Append(',');
                json.Append('{');
                Member(json, "started_at", Stamp(take.StartedAt)).Append(",\"from_time_s\":");
                Number(json, take.FromTime).Append(",\"to_time_s\":");
                Number(json, take.ToTime).Append('}');
            }
            json.Append("],");

            json.Append("\"pushes\":[");
            for (int p = 0; p < session.Pushes.Count; p++)
            {
                Push push = session.Pushes[p];
                if (p > 0) json.Append(',');
                json.Append("{\"start_step\":").Append(push.Step).Append(",\"start_time_s\":");
                Number(json, tracks.TimeOf(push.Step)).Append(",\"release_step\":").Append(push.ReleaseStep).Append(",\"release_time_s\":");
                Number(json, tracks.TimeOf(push.ReleaseStep)).Append(",\"end_step\":").Append(push.LastStep).Append(",\"end_time_s\":");
                Number(json, tracks.TimeOf(push.LastStep)).Append(",\"peak_displacement_base\":");
                Vector(json, BaseFrame.VectorFromUnity(push.Displacement)).Append(",\"recovery_s\":");
                Number(json, push.RecoverySeconds).Append('}');
            }
            json.Append("],");

            var turn = new float[4];
            json.Append("\"adjustments\":[");
            for (int a = 0; a < session.Adjustments.Count; a++)
            {
                Adjustment adjustment = session.Adjustments[a];
                if (a > 0) json.Append(',');
                json.Append("{\"step\":").Append(adjustment.Step).Append(",\"time_s\":");
                Number(json, tracks.TimeOf(adjustment.Step)).Append(',');
                Member(json, "made_at", Stamp(adjustment.MadeAt)).Append(",\"displacement_base\":");
                Vector(json, BaseFrame.VectorFromUnity(adjustment.Displacement)).Append(",\"rotation_base\":[");
                BaseFrame.RotationFromUnity(adjustment.Rotation, turn, 0);
                for (int i = 0; i < 4; i++)
                {
                    if (i > 0) json.Append(',');
                    Number(json, turn[i]);
                }
                json.Append("],\"blend_s\":");
                Number(json, adjustment.BlendSeconds).Append('}');
            }
            json.Append("],");

            var row = new float[Rollout.PoseWidth];
            json.Append("\"moved_objects\":[");
            bool anyMoved = false;
            foreach (ObjectTrack track in tracks.Objects)
            {
                if (!track.HasUserPose) continue;
                if (anyMoved) json.Append(',');
                anyMoved = true;
                json.Append('{');
                Member(json, "id", track.Source.id).Append(',');
                Member(json, "name", track.Source.name).Append(",\"from_pose_base\":");
                PoseRow(json, track.Planned[0], row).Append(",\"to_pose_base\":");
                PoseRow(json, track.UserPose, row).Append('}');
            }
            json.Append("],");

            json.Append("\"planned\":");
            Path(json, tracks.PlannedJoints, tracks.PlannedTool, tracks, row).Append(',');
            json.Append("\"corrected\":");
            Path(json, tracks.CorrectedJoints, tracks.CorrectedTool, tracks, row).Append(',');

            json.Append("\"objects\":{");
            for (int o = 0; o < tracks.Objects.Length; o++)
            {
                ObjectTrack track = tracks.Objects[o];
                if (o > 0) json.Append(',');
                // Keyed by what the recording calls the object, as the recording's own files are.
                Text(json, string.IsNullOrEmpty(track.Source.name) ? track.Source.id : track.Source.name).Append(":{");
                Member(json, "id", track.Source.id).Append(",\"planned_pose_base\":");
                PoseRows(json, track.Planned, null, row).Append(",\"corrected_pose_base\":");
                PoseRows(json, track.Corrected, track.HasUserPose ? track.UserPose : (Pose?)null, row).Append('}');
            }
            json.Append("}}");
            return json.ToString();
        }

        private static string Stamp(DateTime time) =>
            time.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        private static StringBuilder Path(StringBuilder json, float[] joints, Pose[] tool, RolloutTracks tracks, float[] row)
        {
            json.Append("{\"joints\":[");
            int width = tracks.JointCount;
            for (int step = 0; step < tracks.Steps; step++)
            {
                if (step > 0) json.Append(',');
                json.Append('[');
                for (int j = 0; j < width; j++)
                {
                    if (j > 0) json.Append(',');
                    Number(json, joints[step * width + j]);
                }
                json.Append(']');
            }
            json.Append("],\"tool_pose_base\":");
            PoseRows(json, tool, null, row);
            return json.Append('}');
        }

        private static StringBuilder PoseRows(StringBuilder json, Pose[] poses, Pose? everywhere, float[] row)
        {
            json.Append('[');
            for (int step = 0; step < poses.Length; step++)
            {
                if (step > 0) json.Append(',');
                PoseRow(json, everywhere ?? poses[step], row);
            }
            return json.Append(']');
        }

        private static StringBuilder PoseRow(StringBuilder json, Pose pose, float[] row)
        {
            BaseFrame.FromUnity(pose, row, 0);
            json.Append('[');
            for (int i = 0; i < row.Length; i++)
            {
                if (i > 0) json.Append(',');
                Number(json, row[i]);
            }
            return json.Append(']');
        }

        private static StringBuilder Vector(StringBuilder json, Vector3 v)
        {
            json.Append('[');
            Number(json, v.x).Append(',');
            Number(json, v.y).Append(',');
            return Number(json, v.z).Append(']');
        }

        private static StringBuilder Member(StringBuilder json, string name, string value)
        {
            Text(json, name).Append(':');
            return Text(json, value);
        }

        // Five decimals: a hundredth of a millimetre, and what the rollout files carry.
        private static StringBuilder Number(StringBuilder json, float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return json.Append('0');
            double rounded = Math.Round(value, 5);
            if (rounded == 0.0) rounded = 0.0;   // no "-0"
            return json.Append(rounded.ToString("0.#####", CultureInfo.InvariantCulture));
        }

        private static StringBuilder Text(StringBuilder json, string text)
        {
            json.Append('"');
            foreach (char c in text ?? "")
            {
                switch (c)
                {
                    case '"': json.Append("\\\""); break;
                    case '\\': json.Append("\\\\"); break;
                    case '\n': json.Append("\\n"); break;
                    case '\r': json.Append("\\r"); break;
                    case '\t': json.Append("\\t"); break;
                    default:
                        if (c < ' ') json.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else json.Append(c);
                        break;
                }
            }
            return json.Append('"');
        }
    }
}
