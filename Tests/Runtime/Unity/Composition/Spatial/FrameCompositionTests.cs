using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Checks composed poses, local route recovery and cross-frame attachment.</summary>
    public sealed class FrameCompositionTests : FrameCompositionTestFixture
    {
        private GameObject _sceneParent;

        /// <summary>Composes independent local groups in doubles and compensates actual scene parents once.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("MatchingOriginCancels")]
        [TestCase("FirstGroupIgnoresSecondOriginMove")]
        [TestCase("FirstGroupAtUnityOrigin")]
        [TestCase("SecondGroupUsesOwnOrigin")]
        [TestCase("SecondGroupFollowsItsOrigin")]
        [TestCase("DirectInputUsesSharedOrigin")]
        [TestCase("FirstGroupRotation")]
        [TestCase("DirectInputRotation")]
        [TestCase("SceneParentPreserved")]
        [TestCase("SharedOriginMoveCompensated")]
        [TestCase("LocalInputPreserved")]
        public void MixedGroups_CancelSharedOriginAndPreserveIndependentFrames(string check)
        {
            // Arrange
            Double3 origin = new Double3(1000000000000, -2000000000000, 3000000000000);
            Quaternion heading = Quaternion.AngleAxis(37, Vector3.up);
            Realm.ReferenceFrame = new ReferenceFrame { Position = origin, Rotation = heading };
            Source first = new Source();
            Source second = new Source();
            Source direct = new Source();
            Anchor a = Realm.GetOrCreateAnchor("a", first);
            Anchor b = Realm.GetOrCreateAnchor("b", second);
            Realm.GetOrCreateAnchor("direct", direct);
            a.ReferenceFrame = new ReferenceFrame { Position = origin, Rotation = heading };
            b.ReferenceFrame = new ReferenceFrame { Position = origin + new Double3(100, 0, 0) };
            GameObject sceneParent = new GameObject("rotated scaled parent");
            _sceneParent = sceneParent;
            sceneParent.transform.SetPositionAndRotation(new Vector3(200, 30, -40), Quaternion.Euler(12, 45, 7));
            sceneParent.transform.localScale = new Vector3(2, 3, 4);
            a.Transform.SetParent(sceneParent.transform, false);

            Ghost localA = first.Arrive("local");
            Ghost localB = second.Arrive("local");
            Ghost shared = direct.Arrive("shared");
            SetPose(localA, new Double3(2.25, 3, 4), Quaternion.AngleAxis(20, Vector3.right));
            SetPose(localB, new Double3(5, 0, 0), Quaternion.identity);
            SetPose(shared, origin + new Double3(7, 0, 0), heading);

            Vector3 offset = new Vector3(2.25f, 3, 4);
            Quaternion inverseHeading = Quaternion.Inverse(heading);

            // Act. Move one local frame, then move the shared frame.
            Realm.Update();
            Vector3 firstPosition = localA.transform.position;
            Vector3 firstGroup = a.Transform.position;
            Vector3 secondPosition = localB.transform.position;
            Vector3 sharedPosition = shared.transform.position;
            Quaternion firstRotation = localA.transform.rotation;
            Quaternion sharedRotation = shared.transform.rotation;

            switch (check)
            {
                case "MatchingOriginCancels":
                    Assert.That(Vector3.Distance(firstPosition, offset), Is.LessThan(0.002f));
                    return;
                case "FirstGroupAtUnityOrigin":
                    Assert.That(firstGroup.magnitude, Is.LessThan(0.002f));
                    return;
                case "SecondGroupUsesOwnOrigin":
                    Assert.That(Vector3.Distance(secondPosition, inverseHeading * new Vector3(105, 0, 0)), Is.LessThan(0.002f));
                    return;
                case "DirectInputUsesSharedOrigin":
                    Assert.That(Vector3.Distance(sharedPosition, inverseHeading * new Vector3(7, 0, 0)), Is.LessThan(0.002f));
                    return;
                case "FirstGroupRotation":
                    Assert.That(Quaternion.Angle(firstRotation, Quaternion.AngleAxis(20, Vector3.right)), Is.LessThan(0.04f));
                    return;
                case "DirectInputRotation":
                    Assert.That(Quaternion.Angle(sharedRotation, Quaternion.identity), Is.LessThan(0.04f));
                    return;
                case "SceneParentPreserved":
                    Assert.That(localA.transform.parent, Is.SameAs(a.Transform));
                    return;
            }

            b.ReferenceFrame.Position = origin + new Double3(110, 0, 0);
            Realm.Update();
            Vector3 firstAfterLocalMove = localA.transform.position;
            Vector3 secondAfterLocalMove = localB.transform.position;

            switch (check)
            {
                case "FirstGroupIgnoresSecondOriginMove":
                    Assert.That(Vector3.Distance(firstAfterLocalMove, firstPosition), Is.LessThan(0.002f));
                    return;
                case "SecondGroupFollowsItsOrigin":
                    Assert.That(Vector3.Distance(secondAfterLocalMove, inverseHeading * new Vector3(115, 0, 0)),
                        Is.LessThan(0.002f));
                    return;
            }

            Realm.ReferenceFrame.Position = origin + new Double3(1, 0, 0);
            Realm.Update();

            // Assert
            switch (check)
            {
                case "SharedOriginMoveCompensated":
                    AssertPosition(localA.transform, offset - inverseHeading * Vector3.right, 0.002f);
                    break;
                case "LocalInputPreserved":
                    Assert.That(localA.GetComponent<Spatial>().Position, Is.EqualTo(new Double3(2.25, 3, 4)));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Waits for the first origin, holds a lost origin, and requires compatible data after removing a local route.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("AvailableWithoutOrigin")]
        [TestCase("OutOfRangeWithoutOrigin")]
        [TestCase("FirstOriginProjects")]
        [TestCase("LostOriginHoldsPose")]
        [TestCase("LostOriginRetainsContext")]
        [TestCase("LostOriginUnavailable")]
        [TestCase("ManualOriginProjects")]
        [TestCase("BadAttitudeKeepsOriginTracked")]
        [TestCase("BadAttitudeRetainsContext")]
        [TestCase("BadAttitudeMakesSourceUnavailable")]
        [TestCase("ReplacementOriginProjects")]
        [TestCase("BadAttitudeHoldsPose")]
        [TestCase("RecoveredOriginRestoresContext")]
        [TestCase("RecoveredOriginRestoresSource")]
        [TestCase("RemovedRouteRejectsOldInput")]
        [TestCase("NewInputProjects")]
        [TestCase("NewInputIsInRange")]
        public void MissingSource_RecoversWithoutReinterpretingRetainedLocalOffsets(string check)
        {
            // Arrange
            Source sources = new Source();
            Source grouped = new Source();
            Realm.GetOrCreateAnchor("sources", sources);
            Anchor local = Realm.GetOrCreateAnchor("local", grouped);
            ReferenceFrame frame = new ReferenceFrame
            {
                Source = SpatialSetup.Source(Realm, new Key("sources", EntityKind, "origin"))
            };
            local.ReferenceFrame = frame;
            Ghost a = grouped.Arrive("a");
            SetPose(a, new Double3(2, 0, 0), Quaternion.identity);

            // Act. Publish and replace the origin, then publish an observation in the new space.
            Realm.Update();
            bool availableWithoutOrigin = a.IsAvailable;
            bool inRangeWithoutOrigin = a.GetComponent<Spatial>().IsInRange;

            switch (check)
            {
                case "AvailableWithoutOrigin":
                    Assert.That(availableWithoutOrigin, Is.True);
                    return;
                case "OutOfRangeWithoutOrigin":
                    Assert.That(inRangeWithoutOrigin, Is.False);
                    return;
            }

            Ghost origin = sources.Arrive("origin");
            SetPose(origin, new Double3(10, 0, 0), Quaternion.identity);
            Realm.Update();
            Vector3 firstPosition = a.transform.position;

            if (check == "FirstOriginProjects")
            {
                Assert.That(Vector3.Distance(firstPosition, new Vector3(12, 0, 0)), Is.LessThan(0.001f));
                return;
            }

            sources.Leave("origin");
            Realm.Update();
            Vector3 heldPosition = a.transform.position;
            SpatialRuntime runtime = SpatialSetup.For(Realm);
            bool hasHeldContext = runtime.TryGetFrameContext(frame, out ProjectionContext held);

            switch (check)
            {
                case "LostOriginHoldsPose":
                    Assert.That(Vector3.Distance(heldPosition, firstPosition), Is.LessThan(0.001f));
                    return;
                case "LostOriginRetainsContext":
                    Assert.That(hasHeldContext, Is.True);
                    return;
                case "LostOriginUnavailable":
                    Assert.That(held.Source.IsAvailable, Is.False);
                    return;
            }

            frame.Source = null;
            frame.Position = new Double3(20, 0, 0);
            Realm.Update();
            Vector3 manualPosition = a.transform.position;

            if (check == "ManualOriginProjects")
            {
                Assert.That(Vector3.Distance(manualPosition, new Vector3(22, 0, 0)), Is.LessThan(0.001f));
                return;
            }

            // Keep the source attached while its attitude is incompatible with its position.
            origin = sources.Arrive("origin");
            SetPose(origin, new Double3(30, 0, 0), Quaternion.identity);
            frame.Source = SpatialSetup.Source(Realm, origin.Key);
            Realm.Update();
            Vector3 replacementPosition = a.transform.position;

            if (check == "ReplacementOriginProjects")
            {
                Assert.That(Vector3.Distance(replacementPosition, new Vector3(32, 0, 0)), Is.LessThan(0.001f));
                return;
            }
            origin.GetComponent<Spatial>().SetGeographicRotation(0, 0, 0);
            Realm.Update();
            bool originStayedAttached = origin.IsAvailable;
            bool hasIncompatibleContext = runtime.TryGetFrameContext(frame, out ProjectionContext incompatible);
            Vector3 incompatiblePosition = a.transform.position;

            switch (check)
            {
                case "BadAttitudeKeepsOriginTracked":
                    Assert.That(originStayedAttached, Is.True);
                    return;
                case "BadAttitudeRetainsContext":
                    Assert.That(hasIncompatibleContext, Is.True);
                    return;
                case "BadAttitudeMakesSourceUnavailable":
                    Assert.That(incompatible.Source.IsAvailable, Is.False);
                    return;
                case "BadAttitudeHoldsPose":
                    Assert.That(Vector3.Distance(incompatiblePosition, replacementPosition), Is.LessThan(0.001f));
                    return;
            }

            origin.GetComponent<Spatial>().SetSourceRotation(Quaternion.identity);
            Realm.Update();
            bool hasRecoveredContext = runtime.TryGetFrameContext(frame, out ProjectionContext recovered);

            switch (check)
            {
                case "RecoveredOriginRestoresContext":
                    Assert.That(hasRecoveredContext, Is.True);
                    return;
                case "RecoveredOriginRestoresSource":
                    Assert.That(recovered.Source.IsAvailable, Is.True);
                    return;
            }

            local.ReferenceFrame = null;
            Realm.Update();
            bool inRangeWithoutRoute = a.GetComponent<Spatial>().IsInRange;

            if (check == "RemovedRouteRejectsOldInput")
            {
                Assert.That(inRangeWithoutRoute, Is.False);
                return;
            }

            SetPose(a, new Double3(32, 0, 0), Quaternion.identity);
            Realm.Update();

            // Assert
            switch (check)
            {
                case "NewInputProjects":
                    AssertPosition(a.transform, new Vector3(32, 0, 0));
                    break;
                case "NewInputIsInRange":
                    Assert.That(a.GetComponent<Spatial>().IsInRange, Is.True);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>
        /// Embeds local offsets at a geographic source and composes ECEF body attitudes before the outer tangent projection.
        /// </summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("LocalPosition")]
        [TestCase("LocalRotation")]
        [TestCase("RawVelocity")]
        [TestCase("CartesianInput")]
        public void GeographicGroup_PreservesLocalPoseAndRawMotionWhenOriginsMatch(string check)
        {
            // Arrange
            GeoPosition origin = new GeoPosition(52.52, 13.405, 45);
            ReferenceFrame outer = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            outer.SetGeographicRotation(40, 10, 5);
            Realm.ReferenceFrame = outer;
            Source grouped = new Source();
            Anchor local = Realm.GetOrCreateAnchor("local", grouped);
            ReferenceFrame inner = new ReferenceFrame { Space = ReferenceSpace.Geographic, GeographicPosition = origin };
            inner.SetGeographicRotation(40, 10, 5);
            local.ReferenceFrame = inner;
            Ghost a = grouped.Arrive("a");
            Quaternion rotation = Quaternion.Euler(7, 15, 3);
            SetPose(a, new Double3(0.125, 3, 4), rotation);
            a.GetComponent<Spatial>().SetCartesianVelocity(new Double3(1, 2, 3));

            // Act
            Realm.Update();

            // Assert
            switch (check)
            {
                case "LocalPosition":
                    AssertPosition(a.transform, new Vector3(0.125f, 3, 4), 0.0001f);
                    break;
                case "LocalRotation":
                    AssertRotation(a.transform, rotation);
                    break;
                case "RawVelocity":
                    Assert.That(a.GetComponent<Spatial>().Velocity, Is.EqualTo(new Double3(1, 2, 3)));
                    break;
                case "CartesianInput":
                    Assert.That(a.GetComponent<Spatial>().InputContext.Space, Is.EqualTo(ReferenceSpace.Cartesian));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Cross-frame attachments inherit one final parent pose and detach back to their own local route.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("ParentPosition")]
        [TestCase("AttachedChildPosition")]
        [TestCase("AttachedChildRotation")]
        [TestCase("ChildSceneParent")]
        [TestCase("NestedAnchorPosition")]
        [TestCase("DetachedChildPosition")]
        [TestCase("DetachedChildRotation")]
        [TestCase("DetachedSourcePosition")]
        public void CrossFrameAttachment_BypassesChildFrameAndIgnoresSceneAnchorNesting(string check)
        {
            // Arrange
            Realm.ReferenceFrame = new ReferenceFrame { Position = new Double3(100, 0, 0) };
            Source first = new Source();
            Source second = new Source();
            Anchor a = Realm.GetOrCreateAnchor("a", first);
            Anchor b = Realm.GetOrCreateAnchor("b", second);
            a.ReferenceFrame = new ReferenceFrame { Position = new Double3(200, 0, 0) };
            b.ReferenceFrame = new ReferenceFrame { Position = new Double3(500, 0, 0) };
            b.Transform.SetParent(a.Transform, false);
            b.Transform.localScale = new Vector3(3, 4, 5);
            Ghost parent = first.Arrive("parent");
            Ghost child = second.Arrive("child");
            SetPose(parent, new Double3(2, 0, 0), Quaternion.AngleAxis(90, Vector3.up));
            SetPose(child, new Double3(7, 0, 0), Quaternion.identity);
            Spatial spatial = child.GetComponent<Spatial>();

            // Act. Attach across frames, then detach back to the original route.
            spatial.Attach(parent.Key, Vector3.forward);
            Realm.Update();
            Vector3 attached = child.transform.position;
            Quaternion attachedRotation = child.transform.rotation;

            switch (check)
            {
                case "ParentPosition":
                    AssertPosition(parent.transform, new Vector3(102, 0, 0));
                    return;
                case "AttachedChildPosition":
                    Assert.That(Vector3.Distance(attached, new Vector3(103, 0, 0)), Is.LessThan(0.001f));
                    return;
                case "AttachedChildRotation":
                    Assert.That(Quaternion.Angle(attachedRotation, parent.transform.rotation), Is.LessThan(0.04f));
                    return;
                case "ChildSceneParent":
                    Assert.That(child.transform.parent, Is.SameAs(b.Transform));
                    return;
                case "NestedAnchorPosition":
                    AssertPosition(b.Transform, new Vector3(400, 0, 0));
                    return;
            }

            spatial.Detach();
            Realm.Update();

            // Assert

            switch (check)
            {
                case "DetachedChildPosition":
                    AssertPosition(child.transform, new Vector3(407, 0, 0));
                    break;
                case "DetachedChildRotation":
                    AssertRotation(child.transform, Quaternion.identity);
                    break;
                case "DetachedSourcePosition":
                    Assert.That(spatial.Position, Is.EqualTo(new Double3(7, 0, 0)));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>A group with a nonfinite composed position leaves neighboring groups and direct inputs usable.</summary>
        /// <param name="check">The observed result to verify.</param>
        [TestCase("OverflowingRootRemainsTracked")]
        [TestCase("OverflowingRootIsOutOfRange")]
        [TestCase("OtherLocalRootIsInRange")]
        [TestCase("OtherLocalRootPosition")]
        [TestCase("SharedRootPosition")]
        public void CompositionOverflow_LeavesOtherInputsUsable(string check)
        {
            // Arrange. Finite inputs can overflow when the frame origin and local offset are added.
            Double3 extreme = new Double3(1e308, 0, 0);
            Realm.ReferenceFrame = new ReferenceFrame { Position = extreme };
            Source first = new Source();
            Source second = new Source();
            Source direct = new Source();
            Realm.GetOrCreateAnchor("a", first).ReferenceFrame = new ReferenceFrame { Position = extreme };
            Realm.GetOrCreateAnchor("b", second).ReferenceFrame = new ReferenceFrame { Position = extreme };
            Realm.GetOrCreateAnchor("direct", direct);
            Ghost localA = first.Arrive("local");
            Ghost localB = second.Arrive("local");
            Ghost shared = direct.Arrive("shared");
            SetPose(localA, extreme, Quaternion.identity);
            SetPose(localB, default(Double3), Quaternion.identity);
            SetPose(shared, extreme, Quaternion.identity);

            // Act
            Realm.Update();

            // Assert
            switch (check)
            {
                case "OverflowingRootRemainsTracked":
                    Assert.That(localA.IsAvailable, Is.True);
                    break;
                case "OverflowingRootIsOutOfRange":
                    Assert.That(localA.GetComponent<Spatial>().IsInRange, Is.False);
                    break;
                case "OtherLocalRootIsInRange":
                    Assert.That(localB.GetComponent<Spatial>().IsInRange, Is.True);
                    break;
                case "OtherLocalRootPosition":
                    AssertPosition(localB.transform, Vector3.zero);
                    break;
                case "SharedRootPosition":
                    AssertPosition(shared.transform, Vector3.zero);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(check), check, "Unknown test case.");
            }
        }

        /// <summary>Releases the scene parent after the realm destroys its tracked roots.</summary>
        protected override void AfterRealmDisposed()
        {
            if (_sceneParent != null)
            {
                UnityEngine.Object.DestroyImmediate(_sceneParent);
                _sceneParent = null;
            }
        }

        private static void AssertRotation(Transform transform, Quaternion expected)
        {
            Assert.That(Quaternion.Angle(transform.rotation, expected), Is.LessThan(0.04f));
        }
    }
}
