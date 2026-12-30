namespace FitnessApp.Client.Badges;

// Successful responses arrive after the source action commits. The server still derives every award from saved history.
public sealed class BadgeActivity
{
    public event Action? Saved;

    public void ObserveSuccessfulRequest(HttpMethod method, string path)
    {
        var segments = path.TrimStart('/').Split('/');
        var affectsBadges = (method.Method, segments) switch
        {
            ("POST", ["api", "running", "results", "manual"]) => true,
            ("POST", ["api", "running", "sessions", _, "complete"]) => true,
            ("PUT", ["api", "running", "results", _]) => true,
            ("PUT", ["api", "running", "plans", _, "schedule"]) => true,
            ("PUT" or "DELETE", ["api", "running", "plans", _]) => true,
            ("PUT", ["api", "calendar", "running", _, "move"]) => true,
            ("POST", ["api", "strength", "programs", _, "workouts", _, "complete"]) => true,
            ("POST", ["api", "nutrition", "entries"]) => true,
            ("POST", ["api", "nutrition", "recipes", _, "entries"]) => true,
            ("PUT" or "DELETE", ["api", "nutrition", "entries", _]) => true,
            ("PUT", ["api", "goals", _, "complete"]) => true,
            ("DELETE", ["api", "goals", _]) => true,
            _ => false
        };

        if (affectsBadges)
            Saved?.Invoke();
    }
}
