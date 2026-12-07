namespace TaskPlanner.Core.Graph
{
    /// <summary>
    /// The hidden single-value extended property that marks the app's own events (SPEC section 7, "Ownership tag").
    /// The GUID namespace belongs to this app and must never change. The tag alone never grants a write (control C1).
    /// </summary>
    public static class OwnershipTag
    {
        public const string Namespace = "{6f3c2a9e-4b71-4d0e-9a35-1c8e7b52d4a0}";
        public const string Name = "TaskPlannerBlock";
        public const string PropertyId = "String " + Namespace + " Name " + Name;
    }
}
