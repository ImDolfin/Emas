using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace Emas.Tests
{
    /// <summary>Verifies late-bound entity attachments and the handoff back to absolute spatial input.</summary>
    public sealed class AttachmentTests
    {
        [RequireComponent(typeof(Spatial))]
        private sealed class Root : Ghost
        {
        }

        private sealed class Source : PresenceDetector
        {
            internal Ghost Arrive(string entityId)
            {
                return GetOrCreate<Root>(entityId, AttachmentKind);
            }

            internal void Leave(string entityId)
            {
                Disappear(AttachmentKind, entityId);
            }
        }

        private static readonly Kind AttachmentKind = new Kind("attachment.entity");
        private readonly List<UnityEngine.Object> _assets = new List<UnityEngine.Object>();
        private Realm _realm;
        private Source _parts;
        private Source _parents;
        private Anchor _partsAnchor;

        /// <summary>Creates independent part and parent detectors with synchronous spatial computation.</summary>
        [SetUp]
        public void SetUp()
        {
            _realm = new Realm();
            SpatialSetup.For(_realm).Timing.Playback = new SynchronousPlayback();
            _parts = new Source();
            _parents = new Source();
            _partsAnchor = _realm.GetOrCreateAnchor("parts", _parts);
            _realm.GetOrCreateAnchor("parents", _parents);
        }

        /// <summary>Releases entity lifetimes and authored presentation assets.</summary>
        [TearDown]
        public void TearDown()
        {
            _realm.Dispose();
            for (int index = _assets.Count - 1; index >= 0; index--)
            {
                UnityEngine.Object.DestroyImmediate(_assets[index]);
            }
            _assets.Clear();
        }

        /// <summary>A late parent resolves a chain without applying scene scale to attachment offsets.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ViewWaitsForParent")]
        [TestCase("ViewRecoversWithParent")]
        [TestCase("PositionComposesOffsets")]
        [TestCase("RotationComposesOffsets")]
        [TestCase("RootKeepsAnchorParent")]
        public void LateParent_ResolvesTheAttachmentChain(string observation)
        {
            // Arrange. Discover the child chain before the parent.
            RegisterView();
            _partsAnchor.Transform.SetPositionAndRotation(new Vector3(100, -20, 7), Quaternion.AngleAxis(20, Vector3.up));
            _partsAnchor.Transform.localScale = new Vector3(2, 3, 4);
            Ghost tip = _parts.Arrive("tip");
            Spatial tipSpatial = tip.GetRequired<Spatial>();
            tipSpatial.Attach(new Key("parts", AttachmentKind, "mount"), Vector3.right,
                Quaternion.AngleAxis(30, Vector3.right));
            Ghost mount = _parts.Arrive("mount");
            Key parentKey = new Key("parents", AttachmentKind, "vehicle");
            mount.GetRequired<Spatial>().Attach(parentKey, new Vector3(0, 0, 2), Quaternion.AngleAxis(-90, Vector3.up));
            _realm.Update();
            bool wasDeferred = _realm.Manifest(tip) == null;

            // Act. Publish the initial parent pose under a scaled scene transform.
            Ghost parent = _parents.Arrive("vehicle");
            Spatial parentSpatial = parent.GetRequired<Spatial>();
            parentSpatial.SetCartesianPosition(new Double3(10, 20, 30));
            parentSpatial.SetSourceRotation(Quaternion.AngleAxis(90, Vector3.up));
            parent.transform.localScale = new Vector3(2, 3, 4);
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "ViewWaitsForParent":
                    Assert.That(wasDeferred, Is.True);
                    break;
                case "ViewRecoversWithParent":
                    Assert.That(tip.GetComponentInChildren<View>(), Is.Not.Null);
                    break;
                case "PositionComposesOffsets":
                    AssertPosition(tip, new Vector3(13, 20, 30));
                    break;
                case "RotationComposesOffsets":
                    AssertRotation(tip, Quaternion.AngleAxis(30, Vector3.right));
                    break;
                case "RootKeepsAnchorParent":
                    Assert.That(tip.transform.parent, Is.SameAs(_partsAnchor.Transform));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>A replacement parent under the same key resolves the retained attachment.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("LossSuppressesPlacement")]
        [TestCase("KeyResolvesToReplacement")]
        [TestCase("PlacementUsesReplacementPose")]
        public void ParentRediscovery_ReacquiresTheNewRoot(string observation)
        {
            // Arrange. Remove the already resolved parent without detaching its child.
            Ghost original = _parents.Arrive("vehicle");
            original.GetRequired<Spatial>().SetCartesianPosition(new Double3(10, 20, 30));
            Ghost part = _parts.Arrive("part");
            Spatial spatial = part.GetRequired<Spatial>();
            spatial.Attach(original.Key, Vector3.forward);
            _realm.Update();
            _parents.Leave("vehicle");
            _realm.Update();
            bool missingParentSuppressedPart = !spatial.IsInRange;

            // Act
            Ghost replacement = _parents.Arrive("vehicle");
            replacement.GetRequired<Spatial>().SetCartesianPosition(new Double3(5, 6, 7));
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "LossSuppressesPlacement":
                    Assert.That(missingParentSuppressedPart, Is.True);
                    break;
                case "KeyResolvesToReplacement":
                    Assert.That(spatial.AttachedTo, Is.EqualTo(replacement.Key));
                    break;
                case "PlacementUsesReplacementPose":
                    AssertPosition(part, new Vector3(5, 6, 8));
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Detaching in a Geographic reference resumes the newest absolute pose received while attached.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("PositionUsesGeographicInput")]
        [TestCase("RotationUsesGeographicInput")]
        public void Detach_ResumesTheLatestGeographicPose(string observation)
        {
            // Arrange. Receive a new absolute pose while the part is still attached.
            Ghost parent = _parents.Arrive("vehicle");
            GeoPosition origin = new GeoPosition(10, 10, 100);
            Spatial parentSpatial = parent.GetRequired<Spatial>();
            parentSpatial.SetGeographicPosition(origin);
            parentSpatial.SetGeographicRotation(180, 30, 20);
            ReferenceFrame frame = new ReferenceFrame
            {
                Space = ReferenceSpace.Geographic,
                Coordinates = CoordinateSystem.NorthEastDown,
                Source = SpatialSetup.Source(_realm, parent.Key),
                UnityPosition = new Vector3(5, 6, 7),
                UnityRotation = Quaternion.AngleAxis(90, Vector3.up)
            };
            SpatialSetup.For(_realm).Timing.ClockReference = frame.Source;
            _realm.ReferenceFrame = frame;
            Ghost part = _parts.Arrive("part");
            Spatial spatial = part.GetRequired<Spatial>();
            spatial.Attach(parent.Key, new Vector3(1, 0, 2));
            spatial.SetGeographicPosition(new GeoPosition(-20, -20, 0));
            _realm.Update();
            spatial.SetGeographicPosition(origin);
            spatial.SetGeographicRotation(180, 30, 20);
            _realm.Update();

            // Act
            spatial.Detach();
            _realm.Update();

            // Assert. Detaching uses the new absolute pose instead of either the old packet or the local offset.
            switch (observation)
            {
                case "PositionUsesGeographicInput":
                    AssertPosition(part, frame.UnityPosition);
                    break;
                case "RotationUsesGeographicInput":
                    AssertRotation(part, frame.UnityRotation);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Visibility for an attached root uses the composed offset rather than its raw position.</summary>
        [Test]
        public void AttachmentRange_UsesTheComposedPosition()
        {
            // Arrange. Place the raw observation at the origin and attach just outside the radius.
            _realm.ReferenceFrame = new ReferenceFrame { Position = default, MaxDistance = 10 };
            Ghost parent = _parents.Arrive("vehicle");
            parent.GetRequired<Spatial>().SetCartesianPosition(default);
            Spatial part = _parts.Arrive("part").GetRequired<Spatial>();
            part.SetCartesianPosition(default);
            part.Attach(parent.Key, new Vector3(11, 0, 0));

            // Act
            _realm.Update();

            // Assert
            Assert.That(part.IsInRange, Is.False);
        }

        /// <summary>Breaking an attachment cycle restores placement for the suppressed descendants.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("CycleSuppressesPlacement")]
        [TestCase("BreakingCycleRestoresPosition")]
        [TestCase("BreakingCycleRestoresRange")]
        public void AttachmentCycle_RecoversWhenBroken(string observation)
        {
            // Arrange. Place a child on a chain with a cycle and a retained absolute position.
            Ghost child = _parts.Arrive("child");
            Ghost first = _parts.Arrive("first");
            Ghost second = _parts.Arrive("second");
            Spatial childSpatial = child.GetRequired<Spatial>();
            Spatial secondSpatial = second.GetRequired<Spatial>();
            first.GetRequired<Spatial>().Attach(second.Key, Vector3.right);
            secondSpatial.Attach(first.Key, Vector3.up);
            childSpatial.Attach(first.Key, Vector3.forward);
            secondSpatial.SetCartesianPosition(new Double3(10, 20, 30));
            _realm.Update();
            bool cycleSuppressedChild = !childSpatial.IsInRange;

            // Act
            secondSpatial.Detach();
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "CycleSuppressesPlacement":
                    Assert.That(cycleSuppressedChild, Is.True);
                    break;
                case "BreakingCycleRestoresPosition":
                    AssertPosition(child, new Vector3(11, 20, 31));
                    break;
                case "BreakingCycleRestoresRange":
                    Assert.That(childSpatial.IsInRange, Is.True);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        /// <summary>Invalid keys and poses are rejected before creating an attachment.</summary>
        /// <param name="input">The invalid argument to supply.</param>
        /// <param name="exceptionType">The expected rejection type.</param>
        [TestCase("DefaultKey", typeof(ArgumentException))]
        [TestCase("SelfAttachment", typeof(ArgumentException))]
        [TestCase("NonfiniteOffset", typeof(ArgumentOutOfRangeException))]
        [TestCase("InvalidRotation", typeof(ArgumentOutOfRangeException))]
        public void Attach_RejectsInvalidInput(string input, Type exceptionType)
        {
            // Arrange
            Ghost part = _parts.Arrive("part");
            Key target = new Key("parents", AttachmentKind, "later");

            // Act and assert
            Assert.Throws(exceptionType, InvalidAttachment(part, target, input));
        }

        /// <summary>Invalid requests cannot replace an attachment already waiting for its parent.</summary>
        /// <param name="input">The invalid argument to supply.</param>
        [TestCase("DefaultKey")]
        [TestCase("SelfAttachment")]
        [TestCase("NonfiniteOffset")]
        [TestCase("InvalidRotation")]
        public void Attach_InvalidInputPreservesPendingTarget(string input)
        {
            // Arrange
            Ghost part = _parts.Arrive("part");
            Spatial spatial = part.GetRequired<Spatial>();
            Key missing = new Key("parents", AttachmentKind, "later");
            spatial.Attach(missing, Vector3.right);

            // Act
            SpatialTestFixture.CaptureException(InvalidAttachment(part, missing, input));

            // Assert
            Assert.That(spatial.AttachedTo, Is.EqualTo(missing));
        }

        /// <summary>Detaching without an accepted absolute position leaves presentation pending.</summary>
        /// <param name="observation">The behavior to check for this scenario.</param>
        [TestCase("ClearsAttachment")]
        [TestCase("PlacementStaysPending")]
        public void Detach_WithoutAbsolutePositionKeepsPlacementPending(string observation)
        {
            // Arrange. Attach to a posed parent without publishing a position for the part.
            Ghost parent = _parents.Arrive("vehicle");
            parent.GetRequired<Spatial>().SetCartesianPosition(new Double3(1, 0, 0));
            Spatial part = _parts.Arrive("part").GetRequired<Spatial>();
            part.Attach(parent.Key, Vector3.right);
            _realm.Update();

            // Act
            part.Detach();
            _realm.Update();

            // Assert
            switch (observation)
            {
                case "ClearsAttachment":
                    Assert.That(part.AttachedTo, Is.Null);
                    break;
                case "PlacementStaysPending":
                    Assert.That(part.IsInRange, Is.False);
                    break;
                default:
                    throw new System.ArgumentOutOfRangeException(nameof(observation), observation, "Unknown test case.");
            }
        }

        private void RegisterView()
        {
            GameObject prefab = new GameObject("attached view");
            prefab.SetActive(false);
            ManifestationBlueprint blueprint = ScriptableObject.CreateInstance<ManifestationBlueprint>();
            blueprint.Configure(AttachmentKind, null, null, prefab);
            _assets.Add(prefab);
            _assets.Add(blueprint);
            _realm.RegisterManifestationBlueprint(blueprint);
        }

        private static TestDelegate InvalidAttachment(Ghost part, Key target, string input)
        {
            Spatial spatial = part.GetRequired<Spatial>();
            switch (input)
            {
                case "DefaultKey":
                    return () => spatial.Attach(default, Vector3.zero);
                case "SelfAttachment":
                    return () => spatial.Attach(part.Key, Vector3.zero);
                case "NonfiniteOffset":
                    return () => spatial.Attach(target, new Vector3(float.NaN, 0, 0));
                case "InvalidRotation":
                    return () => spatial.Attach(target, Vector3.zero, default);
                default:
                    throw new ArgumentOutOfRangeException(nameof(input));
            }
        }

        private static void AssertPosition(Ghost ghost, Vector3 expected)
        {
            Assert.That(Vector3.Distance(ghost.transform.position, expected), Is.LessThan(0.0001f));
        }

        private static void AssertRotation(Ghost ghost, Quaternion expected)
        {
            Assert.That(Quaternion.Angle(ghost.transform.rotation, expected), Is.LessThan(0.05f));
        }
    }
}
