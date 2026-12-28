using CardboardXR.Demos;
using CardboardXR.Demos.Labels;
using UnityEngine;

namespace ProjectBootstrap
{
    // Label Benda: its app library entry and its starter scene (see DemoSetup). The build adds the
    // entry and makes the scene once, then never overwrites either.
    class LabelsSetup : DemoSetup
    {
        public override string Name => "Labels";

        public override DemoCatalog.Entry Entry => new()
        {
            Id = "labels",
            Title = "Label Benda",
            Description = "Kenali benda di ruangan secara real-time dengan label 3D Bahasa Indonesia dan tanya Gemini dengan suara.",
            Tagline = "Label nama benda real-time + tanya suara Gemini",
            Icon = "label",
            Tint = new Color(0.14f, 0.52f, 0.72f),
            Requirements = new DemoRequirements { SixDof = Need.On, Passthrough = Need.On, Hands = Need.Off, ScanSurfaces = true },
        };

        public override void BuildScene(string folder)
        {
            new GameObject("Labels Demo").AddComponent<LabelsDemo>();

            // What the demo shows in VR, which passthrough hides: a dark floor with a faint grid every
            // half meter, for a sense of space and scale.
            var environment = DemoAssets.Environment();
            var grid = StereoBuilder.SaveAsset(DemoAssets.CreateGridTexture(), $"{folder}/Grid.asset");
            const float floorSize = 30f;
            DemoAssets.Floor(environment.transform,
                StereoBuilder.CreateMaterial("Labels Floor", DemoAssets.Unlit, Color.white, grid, floorSize / 0.5f, folder), floorSize);
        }
    }
}
