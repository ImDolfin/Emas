using System;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies frame graph ownership and cycle rejection during registration and sampling.</summary>
    public sealed class FrameGraphMutationTests
    {
        private sealed class FrameSource : ISpatialSource
        {
            /// <summary>Stores an application callback invoked during sampling.</summary>
            internal Action Sampled;

            /// <summary>Copies one independent Cartesian origin.</summary>
            /// <returns>A valid origin with no tracking host.</returns>
            public SpatialSource Observe()
            {
                return new SpatialSource(default(Double3), Quaternion.identity, SpatialInputContext.Identity);
            }

            /// <summary>Allows a graph edit while the runtime is evaluating its captured graph.</summary>
            /// <param name="evaluation">The immutable shared evaluation.</param>
            /// <returns>The same source origin.</returns>
            public SpatialSource Sample(SpatialEvaluation evaluation)
            {
                Sampled?.Invoke();
                return Observe();
            }

            /// <summary>Keeps this stateless source unchanged at reset boundaries.</summary>
            /// <param name="reason">The requested reset.</param>
            public void Reset(SpatialResetReason reason)
            {
            }
        }

        /// <summary>Rejects graph cycles and makes disposed registration handles harmless after replacement.</summary>
        [Test]
        public void Registration_DisallowsCyclesAndKeepsReplacementOwnership()
        {
            // Arrange
            using (SpatialRuntime runtime = new SpatialRuntime(new FrameCompositionTestFixture.TestClock()))
            {
                ReferenceFrame definition = new ReferenceFrame { Position = new Double3(1, 2, 3) };
                FrameRegistration first = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);
                FrameRegistration other = runtime.RegisterFrame(new ReferenceFrame { Position = new Double3(4, 5, 6) },
                    SpatialInputBasis.FrameLocal);

                // Act and assert. Connect the frames and reject the reverse edge.
                runtime.Connect(first, other);
                Assert.Throws<InvalidOperationException>(() => runtime.Connect(other, first));

                // Act. Replace the first registration and dispose its old handle again.
                first.Dispose();
                FrameRegistration replacement = runtime.RegisterFrame(definition, SpatialInputBasis.FrameLocal);
                first.Dispose();
                runtime.Update();

                // Assert
                Assert.That(first.IsActive, Is.False);
                Assert.That(replacement.IsActive, Is.True);
                Assert.That(replacement.IsAvailable, Is.True);
                Assert.That(replacement.Id, Is.Not.EqualTo(first.Id));

                // Act and assert. Reject connections from the old handle.
                Assert.Throws<InvalidOperationException>(() => runtime.Connect(first, replacement));
                replacement.Dispose();
                other.Dispose();
            }
        }

        /// <summary>Rejects cycles across multiple queued graph edits made by one source callback.</summary>
        [Test]
        public void SourceCallback_ValidatesQueuedGraphChangesBeforePublication()
        {
            // Arrange
            using (SpatialRuntime runtime = new SpatialRuntime(new FrameCompositionTestFixture.TestClock()))
            {
                FrameSource source = new FrameSource();
                runtime.RegisterFrame(new ReferenceFrame { Source = source }, SpatialInputBasis.Shared);
                FrameRegistration a = runtime.RegisterFrame(
                    new ReferenceFrame { Position = default(Double3) },
                    SpatialInputBasis.FrameLocal);
                FrameRegistration b = runtime.RegisterFrame(
                    new ReferenceFrame { Position = default(Double3) },
                    SpatialInputBasis.FrameLocal);
                bool called = false;
                bool rejected = false;
                source.Sampled = () =>
                {
                    called = true;
                    runtime.Connect(a, b);
                    try
                    {
                        runtime.Connect(b, a);
                    }
                    catch (InvalidOperationException)
                    {
                        rejected = true;
                    }
                    source.Sampled = null;
                };

                // Act. Apply the queued edges.
                runtime.Update();

                // Assert
                Assert.That(called, Is.True);
                Assert.That(rejected, Is.True, "The second queued edge must be rejected during the callback.");

                // Act and assert. Check that the published graph still rejects the reverse edge.
                runtime.Update();
                Assert.Throws<InvalidOperationException>(() => runtime.Connect(b, a));
            }
        }
    }
}
