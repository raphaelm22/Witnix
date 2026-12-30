namespace Witnix.Platform.Mac;

/// Whether the user asked the system for less motion.
public static class MotionPreference
{
    /// System Settings > Accessibility > Display > "Reduce motion" is on.
    public static bool Reduced => Native.ReduceMotion() != 0;
}
