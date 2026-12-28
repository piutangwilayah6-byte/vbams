using CardboardXR.Demos.Labels;
using NUnit.Framework;
using UnityEngine;

namespace CardboardXR.Demos.Labels.Tests
{
    public class LabelsTests
    {
        [Test]
        public void ParseAndValidate_AcceptsValidJsonAndSortsAndCapsAtFive()
        {
            const string json = @"{
                ""labels"": [
                    { ""name_id"": ""Gelas"", ""box_2d"": [400, 500, 520, 580], ""confidence"": 0.72 },
                    { ""name_id"": ""Meja"", ""box_2d"": [500, 100, 900, 800], ""confidence"": 0.95 },
                    { ""name_id"": ""Laptop"", ""box_2d"": [350, 300, 550, 600], ""confidence"": 0.89 },
                    { ""name_id"": ""Kursi"", ""box_2d"": [520, 50, 950, 260], ""confidence"": 0.81 },
                    { ""name_id"": ""Pintu"", ""box_2d"": [100, 750, 900, 980], ""confidence"": 0.85 },
                    { ""name_id"": ""Lampu"", ""box_2d"": [50, 400, 180, 520], ""confidence"": 0.60 }
                ]
            }";

            var parsed = LabelJsonParser.ParseAndValidate(json, minConfidence: 0.55f, maxLabels: 5);

            Assert.AreEqual(5, parsed.Count);
            Assert.AreEqual("Meja", parsed[0].NameId);
            Assert.AreEqual("Laptop", parsed[1].NameId);
            Assert.AreEqual("Pintu", parsed[2].NameId);
            Assert.AreEqual("Kursi", parsed[3].NameId);
            Assert.AreEqual("Gelas", parsed[4].NameId);
        }

        [Test]
        public void ParseAndValidate_RejectsMalformedOutOfRangeLowConfidenceAndInvertedBoxes()
        {
            Assert.AreEqual(0, LabelJsonParser.ParseAndValidate("not json at all").Count);
            Assert.AreEqual(0, LabelJsonParser.ParseAndValidate("").Count);

            const string badItems = @"{
                ""labels"": [
                    { ""name_id"": ""LowConf"", ""box_2d"": [100, 100, 200, 200], ""confidence"": 0.40 },
                    { ""name_id"": ""OutOfRange"", ""box_2d"": [-10, 100, 200, 1200], ""confidence"": 0.90 },
                    { ""name_id"": ""Inverted"", ""box_2d"": [300, 100, 200, 200], ""confidence"": 0.90 },
                    { ""name_id"": ""ShortBox"", ""box_2d"": [100, 200], ""confidence"": 0.90 },
                    { ""name_id"": """", ""box_2d"": [100, 100, 200, 200], ""confidence"": 0.90 },
                    { ""name_id"": ""Valid"", ""box_2d"": [100, 100, 250, 250], ""confidence"": 0.65 }
                ]
            }";

            var parsed = LabelJsonParser.ParseAndValidate(badItems, minConfidence: 0.55f, maxLabels: 5);
            Assert.AreEqual(1, parsed.Count);
            Assert.AreEqual("Valid", parsed[0].NameId);
        }

        [Test]
        public void ParseAndValidate_EnforcesPrivacyRuleForPeople()
        {
            const string json = @"{
                ""labels"": [
                    { ""name_id"": ""Person standing"", ""box_2d"": [100, 200, 800, 600], ""confidence"": 0.92 },
                    { ""name_id"": ""Pria berkacamata"", ""box_2d"": [120, 650, 820, 900], ""confidence"": 0.88 }
                ]
            }";

            var parsed = LabelJsonParser.ParseAndValidate(json, 0.55f, 5);
            Assert.AreEqual(2, parsed.Count);
            Assert.AreEqual("Orang", parsed[0].NameId);
            Assert.AreEqual("Orang", parsed[1].NameId);
        }

        [Test]
        public void TryExtractGenerateContentText_UnescapesGeminiRestEnvelope()
        {
            const string envelope = "{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"{\\\"labels\\\":[{\\\"name_id\\\":\\\"Meja\\\",\\\"box_2d\\\":[500,200,800,700],\\\"confidence\\\":0.9}]}\"}]}}]}";
            Assert.IsTrue(LabelJsonParser.TryExtractGenerateContentText(envelope, out var inner));
            var parsed = LabelJsonParser.ParseAndValidate(inner, 0.55f, 5);
            Assert.AreEqual(1, parsed.Count);
            Assert.AreEqual("Meja", parsed[0].NameId);
        }

        [Test]
        public void BoxToViewportCenterAndRay_MapsTopLeftNormalizedBoxCorrectly()
        {
            var centerBox = new LabelDetection("Meja", 400, 400, 600, 600, 0.9f);
            var uv = LabelGeometry.BoxToViewportCenter(centerBox);
            Assert.AreEqual(0.5f, uv.x, 1e-4f);
            Assert.AreEqual(0.5f, uv.y, 1e-4f);

            var topLeftBox = new LabelDetection("Lampu", 0, 0, 200, 200, 0.8f);
            var topLeftUv = LabelGeometry.BoxToViewportCenter(topLeftBox);
            Assert.AreEqual(0.1f, topLeftUv.x, 1e-4f);
            Assert.AreEqual(0.9f, topLeftUv.y, 1e-4f);

            var ray = LabelGeometry.ViewportToWorldRay(uv, Vector3.zero, Quaternion.identity, Vector2.zero, new Vector2(1.2f, 0.8f));
            Assert.AreEqual(Vector3.forward.x, ray.direction.x, 1e-4f);
            Assert.AreEqual(Vector3.forward.y, ray.direction.y, 1e-4f);
            Assert.AreEqual(Vector3.forward.z, ray.direction.z, 1e-4f);
        }

        [Test]
        public void FallbackDistance_IsAlwaysClampedBetweenHalfAndFourMeters()
        {
            var huge = new LabelDetection("Dinding", 0, 0, 1000, 1000, 0.9f);
            var tiny = new LabelDetection("Gelas", 495, 495, 505, 505, 0.9f);
            Assert.GreaterOrEqual(LabelGeometry.EstimateFallbackDistance(huge), 0.5f);
            Assert.LessOrEqual(LabelGeometry.EstimateFallbackDistance(tiny), 4.0f);
        }

        [Test]
        public void Tracker_DeduplicatesOverlappingBoxesAndNearbyWorldPoints()
        {
            var tracker = new LabelTracker(maxLabels: 5, ttlSeconds: 8f);
            var boxA = new LabelDetection("Meja", 500, 200, 800, 700, 0.85f);
            var boxB = new LabelDetection("Meja", 510, 210, 790, 690, 0.93f);

            tracker.Upsert(boxA, new Vector3(0f, 0.8f, 2.0f), true, now: 1.0f);
            tracker.Upsert(boxB, new Vector3(0.05f, 0.8f, 2.05f), true, now: 2.0f);

            Assert.AreEqual(1, tracker.ActiveLabels.Count);
            Assert.AreEqual(0.93f, tracker.ActiveLabels[0].Confidence, 1e-4f);
            Assert.AreEqual(2.0f, tracker.ActiveLabels[0].LastUpdatedTime, 1e-4f);
        }

        [Test]
        public void Tracker_ExpiresAfterEightSecondsAndFadesBeforeRemoval()
        {
            var tracker = new LabelTracker(maxLabels: 5, ttlSeconds: 8f, fadeSeconds: 1f);
            var box = new LabelDetection("Gelas", 400, 400, 500, 500, 0.9f);
            var item = tracker.Upsert(box, new Vector3(0f, 1f, 1.5f), true, now: 10.0f);

            Assert.AreEqual(1.0f, tracker.ComputeAlpha(item, now: 15.0f), 1e-3f);
            Assert.AreEqual(0.5f, tracker.ComputeAlpha(item, now: 17.5f), 1e-3f);

            var removedBefore = tracker.Tick(now: 17.9f, deltaTime: 0.1f);
            Assert.AreEqual(0, removedBefore);
            Assert.AreEqual(1, tracker.ActiveLabels.Count);

            var removedAtExpiry = tracker.Tick(now: 18.01f, deltaTime: 0.11f);
            Assert.AreEqual(1, removedAtExpiry);
            Assert.AreEqual(0, tracker.ActiveLabels.Count);
        }

        [Test]
        public void Tracker_SmoothsPositionTowardNewTarget()
        {
            var tracker = new LabelTracker(maxLabels: 5, ttlSeconds: 8f, smoothTime: 0.2f);
            var box = new LabelDetection("Laptop", 400, 400, 550, 600, 0.9f);
            var startPos = new Vector3(0f, 1f, 1.5f);
            var newPos = new Vector3(0.2f, 1f, 1.5f);

            var item = tracker.Upsert(box, startPos, true, now: 1.0f);
            tracker.Upsert(box, newPos, true, now: 1.5f);
            tracker.Tick(now: 1.6f, deltaTime: 0.1f);

            Assert.Greater(item.SmoothedPosition.x, startPos.x);
            Assert.Less(item.SmoothedPosition.x, newPos.x);
        }

        [Test]
        public void ThermalPolicy_DegradesRenderScaleAndScanRateAndStopsOnCritical()
        {
            var nominal = ThermalPolicy.Evaluate("nominal");
            var fair = ThermalPolicy.Evaluate("fair");
            var serious = ThermalPolicy.Evaluate("serious");
            var critical = ThermalPolicy.Evaluate("critical");

            Assert.AreEqual(1.0f, nominal.RenderScale, 1e-3f);
            Assert.IsFalse(nominal.StopScanning);

            Assert.Less(fair.RenderScale, nominal.RenderScale);
            Assert.Greater(fair.ScanIntervalSeconds, nominal.ScanIntervalSeconds);

            Assert.Less(serious.RenderScale, fair.RenderScale);
            Assert.Greater(serious.ScanIntervalSeconds, fair.ScanIntervalSeconds);
            Assert.IsFalse(serious.StopScanning);
            Assert.IsNotEmpty(serious.UserMessage);

            Assert.IsTrue(critical.StopScanning);
            Assert.IsNotEmpty(critical.UserMessage);
        }
    }
}
