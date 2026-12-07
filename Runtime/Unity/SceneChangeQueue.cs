using System;
using UnityEngine;

namespace Emas
{
    // Unity rejects ancestor activation changes while a descendant callback is running.
    // Update the entity lookup immediately. Queue scene changes from callbacks until this change finishes.
    internal sealed class SceneChangeQueue
    {
        private readonly struct Change
        {
            internal readonly GameObject Target;
            internal readonly bool Active;
            internal readonly bool Destroy;
            /// <summary>Runs after deactivation and before destruction, including when the target is already gone.</summary>
            internal readonly Action BeforeDestroy;

            /// <summary>Captures one ordered scene change.</summary>
            /// <param name="target">The affected object, which may be destroyed before execution.</param>
            /// <param name="active">The requested activation state.</param>
            /// <param name="destroy">Whether to destroy the object after deactivation.</param>
            /// <param name="beforeDestroy">Optional terminal callback, or null for a plain scene change.</param>
            internal Change(GameObject target, bool active, bool destroy, Action beforeDestroy = null)
            {
                Target = target;
                Active = active;
                Destroy = destroy;
                BeforeDestroy = beforeDestroy;
            }
        }

        private readonly CommandQueue<Change> _pending = new CommandQueue<Change>(Execute);
        private int _deferDepth;

        internal void SetActive(GameObject target, bool active)
        {
            Apply(new Change(target, active, false));
        }

        internal void Destroy(GameObject target)
        {
            Apply(new Change(target, false, true));
        }

        /// <summary>Deactivates an object, runs terminal cleanup, then destroys it in scene-change order.</summary>
        /// <param name="target">The owned object, which may already be destroyed.</param>
        /// <param name="beforeDestroy">Cleanup invoked after deactivation, even when the object is already gone.</param>
        internal void Destroy(GameObject target, Action beforeDestroy)
        {
            Apply(new Change(target, false, true, beforeDestroy));
        }

        /// <summary>Defers scene changes until the corresponding callback cleanup has finished.</summary>
        internal void BeginDeferredChanges()
        {
            _deferDepth++;
        }

        /// <summary>Completes one callback boundary and applies changes when no outer boundary remains.</summary>
        /// <exception cref="InvalidOperationException">No matching deferred boundary is active.</exception>
        internal void EndDeferredChanges()
        {
            if (_deferDepth == 0)
            {
                throw new InvalidOperationException("No deferred scene-change boundary is active.");
            }

            _deferDepth--;
            if (_deferDepth == 0)
            {
                _pending.ExecuteAll();
            }
        }

        private void Apply(Change change)
        {
            _pending.Enqueue(change);
            if (_deferDepth == 0)
            {
                _pending.ExecuteAll();
            }
        }

        private static void Execute(Change change)
        {
            // Disable before destroying so cleanup callbacks run through the same scene-change queue.
            if (change.Target != null && change.Target.activeSelf != change.Active)
            {
                change.Target.SetActive(change.Active);
            }

            if (change.Destroy)
            {
                try
                {
                    change.BeforeDestroy?.Invoke();
                }
                finally
                {
                    if (change.Target != null)
                    {
                        UnityEngine.Object.Destroy(change.Target);
                    }
                }
            }
        }
    }
}
