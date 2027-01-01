using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Sinterweld.Core;

namespace Sinterweld.Runtime
{
    // DragCubeSystem reuses a shared camera and render texture, so bakes must be serialized.
    internal static class DragCubeQueue
    {
        private sealed class BakeJob
        {
            public AvailablePart Part;
            public Action<ConfigNode> OnBaked;
            public TaskCompletionSource<AvailablePart> Completion;
        }

        private static readonly Queue<BakeJob> Pending = new Queue<BakeJob>();
        private static bool _running;

        public static Task<AvailablePart> Enqueue(
            AvailablePart available,
            Action<ConfigNode> onBaked
        )
        {
            var tcs = new TaskCompletionSource<AvailablePart>();
            if (available?.partPrefab == null || DragCubeSystem.Instance == null)
            {
                tcs.TrySetResult(available);
                return tcs.Task;
            }

            Pending.Enqueue(
                new BakeJob
                {
                    Part = available,
                    OnBaked = onBaked,
                    Completion = tcs,
                }
            );

            if (!_running)
            {
                _running = true;
                DragCubeSystem.Instance.StartCoroutine(ProcessQueue());
            }

            return tcs.Task;
        }

        private static IEnumerator ProcessQueue()
        {
            while (Pending.Count > 0)
            {
                BakeJob job = Pending.Dequeue();
                var dragNode = new ConfigNode("DRAG_CUBE");

                SinterweldLog.Trace($"DragCubeQueue: starting SetupDragCubeCoroutine for '{job.Part.name}'");
                yield return DragCubeSystem.Instance.SetupDragCubeCoroutine(
                    job.Part.partPrefab,
                    dragNode
                );
                SinterweldLog.Trace($"DragCubeQueue: SetupDragCubeCoroutine finished for '{job.Part.name}'");

                try
                {
                    // Apply to the live prefab immediately so same-session launches skip re-baking.
                    if (dragNode.HasValue("cube"))
                    {
                        if (job.Part.partPrefab?.DragCubes != null)
                        {
                            job.Part.partPrefab.DragCubes.ClearCubes();
                            job.Part.partPrefab.DragCubes.None = false;
                            job.Part.partPrefab.DragCubes.LoadCubes(dragNode);
                            job.Part.partPrefab.DragCubes.ResetCubeWeights();
                            job.Part.partPrefab.DragCubes.SetDragWeights();
                        }

                        if (job.Part.partConfig != null)
                        {
                            job.Part.partConfig.RemoveNodes("DRAG_CUBE");
                            job.Part.partConfig.AddNode(dragNode.CreateCopy());
                        }
                    }

                    job.OnBaked?.Invoke(dragNode);
                    job.Completion.TrySetResult(job.Part);
                }
                catch (Exception ex)
                {
                    SinterweldLog.Exception($"Drag cube persistence failed for '{job.Part.name}'", ex);
                    job.Completion.TrySetException(ex);
                }
            }

            _running = false;
        }
    }
}
