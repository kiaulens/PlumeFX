using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

// Builds the interactive viewer as a Windows player: <repository>/Viewer/PlumeFX Viewer.exe.
// Command line: Unity.exe -batchmode -quit -projectPath Unity -executeMethod BuildViewer.Build -logFile Unity/build_viewer.log
// The scene Assets/PlumeFX/Viewer/Viewer.unity is written too, so the viewer also runs in the editor's Play mode.
public static class BuildViewer
{
    const string Dir = "Assets/PlumeFX/Viewer";

    public static void Build()
    {
        // The player only contains shaders that something in the build references, so the scene materials are assets
        Material standard = MaterialAsset(Dir + "/ViewerStandard.mat", "Standard");
        Material sky = MaterialAsset(Dir + "/ViewerSky.mat", "Skybox/Procedural");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        GameObject go = new GameObject("PlumeFX Viewer");
        PlumeFX.PlumeViewer viewer = go.AddComponent<PlumeFX.PlumeViewer>();
        viewer.smokeShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/PlumeFXSmoke.shader");
        viewer.compositeShader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/PlumeFXComposite.shader");
        viewer.voxelShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/Shaders/PlumeFXVoxel.compute");
        viewer.standardMaterial = standard;
        viewer.skyMaterial = sky;
        string scenePath = Dir + "/Viewer.unity";
        EditorSceneManager.SaveScene(scene, scenePath);

        // player settings of this build only (restored afterwards: the project also builds the shader bundle)
        string product = PlayerSettings.productName;
        FullScreenMode mode = PlayerSettings.fullScreenMode;
        int width = PlayerSettings.defaultScreenWidth, height = PlayerSettings.defaultScreenHeight;
        bool resizable = PlayerSettings.resizableWindow, background = PlayerSettings.runInBackground;
        var dialog = PlayerSettings.displayResolutionDialog;
        PlayerSettings.productName = "PlumeFX Viewer";
        PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 1600;
        PlayerSettings.defaultScreenHeight = 900;
        PlayerSettings.resizableWindow = true;
        PlayerSettings.runInBackground = true;
        PlayerSettings.displayResolutionDialog = ResolutionDialogSetting.Disabled;
        try
        {
            string exe = Path.GetFullPath(Path.Combine(Application.dataPath, "../../Viewer/PlumeFX Viewer.exe"));
            BuildReport report = BuildPipeline.BuildPlayer(new[] { scenePath }, exe, BuildTarget.StandaloneWindows64, BuildOptions.None);
            Debug.Log("PLUMEFX_VIEWER_BUILD " + report.summary.result + " " + exe + " (" + report.summary.totalErrors + " errors)");
        }
        finally
        {
            PlayerSettings.productName = product;
            PlayerSettings.fullScreenMode = mode;
            PlayerSettings.defaultScreenWidth = width;
            PlayerSettings.defaultScreenHeight = height;
            PlayerSettings.resizableWindow = resizable;
            PlayerSettings.runInBackground = background;
            PlayerSettings.displayResolutionDialog = dialog;
        }
    }

    static Material MaterialAsset(string path, string shader)
    {
        Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (m != null) return m;
        m = new Material(Shader.Find(shader));
        AssetDatabase.CreateAsset(m, path);
        AssetDatabase.SaveAssets();
        return m;
    }
}
