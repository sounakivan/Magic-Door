using UnityEngine;

namespace MagicDoor.Wrench
{
    /// <summary>
    /// A local axis selector, shared by the wrench components that need one.
    ///
    /// Values match the component order of <see cref="Vector3"/> so the enum can index it
    /// directly, and match the ordering Meta's own transformers use for their axis enums.
    /// </summary>
    public enum LocalAxis
    {
        Right = 0,
        Up = 1,
        Forward = 2
    }

    /// <summary>Helpers for turning a <see cref="LocalAxis"/> into a usable vector.</summary>
    public static class LocalAxisExtensions
    {
        /// <summary>The axis as a unit vector in local space.</summary>
        public static Vector3 ToVector(this LocalAxis axis)
        {
            Vector3 vector = Vector3.zero;
            vector[(int)axis] = 1f;
            return vector;
        }

        /// <summary>
        /// The axis as a world-space unit vector, taken from <paramref name="basis"/>'s rotation.
        /// Uses rotation rather than TransformDirection so non-uniform scale cannot skew it.
        /// </summary>
        public static Vector3 ToWorld(this LocalAxis axis, Transform basis)
        {
            return basis == null ? axis.ToVector() : basis.rotation * axis.ToVector();
        }
    }

    /// <summary>Shared geometry helpers used across the wrench components.</summary>
    public static class WrenchMath
    {
        /// <summary>
        /// Extracts the rotation about <paramref name="axis"/> from a quaternion via swing-twist
        /// decomposition, wrapped to (-180, 180]. The axis must be normalised.
        ///
        /// Used both to read wrist roll while setting torque and to work out how far the wrench is
        /// already spun about a bolt when it seats, so it does not swing on attach.
        /// </summary>
        public static float TwistAngleAbout(Quaternion rotation, Vector3 axis)
        {
            Vector3 rotationAxisPart = new Vector3(rotation.x, rotation.y, rotation.z);
            Vector3 projected = Vector3.Project(rotationAxisPart, axis);

            Quaternion twist = new Quaternion(projected.x, projected.y, projected.z, rotation.w);

            // Degenerate near a 180 degree rotation about an axis perpendicular to ours, where the
            // twist component collapses to zero and its direction is undefined.
            float sqrMagnitude = twist.x * twist.x + twist.y * twist.y
                               + twist.z * twist.z + twist.w * twist.w;
            if (sqrMagnitude < 1e-12f) return 0f;

            twist.Normalize();

            float sinHalf = Vector3.Dot(new Vector3(twist.x, twist.y, twist.z), axis);
            float angle = 2f * Mathf.Atan2(sinHalf, twist.w) * Mathf.Rad2Deg;
            return Mathf.DeltaAngle(0f, angle);
        }
    }
}
