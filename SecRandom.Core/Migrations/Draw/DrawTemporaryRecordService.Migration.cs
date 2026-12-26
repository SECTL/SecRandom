namespace SecRandom.Core.Services;

public static partial class CoreRuntimeServiceCollectionExtensions
{
    private sealed partial class DrawTemporaryRecordService
    {
        /// <summary>
        ///     Collapses the legacy per-(gender, group) buckets into the single per-list scope, summing counts so
        ///     an upgraded install keeps every recorded draw instead of silently restarting the repeat limit.
        /// </summary>
        private static void MergeStudentScopes(TemporaryRecordState state)
        {
            if (state.Scopes.Count == 0 || (state.Scopes.Count == 1 && state.Scopes.ContainsKey(ListScopeKey)))
                return;

            var merged = new TemporaryRecordScope();
            foreach (var scope in state.Scopes.Values)
            {
                foreach (var (recordId, record) in scope.Records)
                {
                    if (!merged.Records.TryGetValue(recordId, out var existing))
                    {
                        merged.Records[recordId] = new TemporaryRecordItem
                        {
                            Name = record.Name,
                            Id = record.Id,
                            Count = record.Count,
                            LastDrawnTime = record.LastDrawnTime
                        };
                        continue;
                    }

                    existing.Count = existing.Count > int.MaxValue - record.Count
                        ? int.MaxValue
                        : existing.Count + record.Count;
                    if (record.LastDrawnTime > existing.LastDrawnTime)
                    {
                        existing.LastDrawnTime = record.LastDrawnTime;
                        existing.Name = record.Name;
                        existing.Id = record.Id;
                    }
                }
            }

            state.Scopes.Clear();
            state.Scopes[ListScopeKey] = merged;
        }
    }
}
