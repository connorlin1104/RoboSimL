using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Unity.Robotics.UrdfImporter;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;

// The four headless checks of the URDF import path: a test robot imported, post-processed and
// driven; its mechanisms; mass from geometry; and the joint tool. Each throws on failure.
public static class UrdfValidation
{
    // Menu wrapper for the four headless validators below. They were written for -executeMethod
    // only: each one replaces the open scene outright and reports by throwing, which is correct for
    // a batch run and wrong for a mouse click. Giving them menu items without this wrapper is what
    // made picking one discard unsaved scene edits with no prompt and answer with a raw exception.
    //
    // Same split every validator already uses (ValidationUtil.RunInteractive vs RunBatch): a chance
    // to save first, then a dialog. It lives here rather than in ValidationUtil because these four
    // return void and report by throwing, where ValidationUtil's contract is a Func<string>.
    private static void RunFromMenu(string title, Action run)
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        try
        {
            run();
            EditorUtility.DisplayDialog(title, title + " PASSED. The console has the full summary.", "OK");
        }
        catch (Exception e)
        {
            EditorUtility.DisplayDialog(title, "FAILED\n\n" + e.Message, "OK");
            Debug.LogException(e);
        }
    }

    // Headless end-to-end validation for -executeMethod: imports Assets/TestRobots/testbot.urdf,
    // post-processes it in a scratch scene, and drives it with edit-mode physics. Throws (nonzero
    // exit) on failure; throws "EDITMODE_SIM_UNSUPPORTED ..." specifically when the articulation
    // never moves at all so the orchestrator can pivot to a play-mode test.
    [MenuItem("Tools/RoboSim/Validate/Validate URDF Testbot", false, 63)]
    private static void ValidateTestbotFromMenu() =>
        RunFromMenu("Validate URDF Testbot", RunBatchValidateTestbot);

    public static void RunBatchValidateTestbot()
    {
        const string urdfAssetPath = "Assets/TestRobots/testbot.urdf";
        const string catalogEntryId = "testbot";

        // PostProcess upserts a catalog entry; remember whether it existed so cleanup can
        // remove only what this validation run added.
        bool hadCatalogEntry = RoboSimPaths.HasCatalogEntry(catalogEntryId);
        SimulationMode previousSimulationMode = Physics.simulationMode;
        try
        {
            GameObject robot = ImportUrdfIntoScratchScene(urdfAssetPath);

            // Ground plane (top face at y = 0) and the standard post-process at 10x with the
            // DEFAULT collider replacement on — this is the path the docs tell users to run, so
            // it is the one worth validating (part boxes on the chassis, spheres on wheel links).
            ValidationUtil.CreateGroundPlane();

            // massFromGeometry off: this test asserts a specific drive distance tuned to the URDF's
            // authored masses.
            UrdfPostProcessor.PostProcess(robot, 10f, true, "wheel", keepUrdfInertials: false, massFromGeometry: false);
            robot.transform.position = new Vector3(0f, 1f, 0f); // ~1 unit above the ground

            RobotMotorController motor = robot.GetComponent<RobotMotorController>();
            if (motor == null || motor.leftWheels == null || motor.rightWheels == null ||
                motor.leftWheels.Length != 1 || motor.rightWheels.Length != 1)
                throw new InvalidOperationException(
                    "URDF batch validation FAILED: expected exactly 1 left + 1 right wheel wired on " +
                    $"RobotMotorController, got {motor?.leftWheels?.Length ?? 0} left / {motor?.rightWheels?.Length ?? 0} right.");

            ArticulationBody leftWheel = motor.leftWheels[0];
            ArticulationBody rightWheel = motor.rightWheels[0];
            ArticulationBody rootBody = UrdfPostProcessor.FindArticulationRoot(robot, robot.GetComponentsInChildren<ArticulationBody>(true));
            if (rootBody == null)
                throw new InvalidOperationException("URDF batch validation FAILED: no root ArticulationBody found.");

            // 4) Edit-mode physics: manual stepping only works in Script simulation mode.
            Physics.simulationMode = SimulationMode.Script;

            for (int i = 0; i < 100; i++) Physics.Simulate(0.01f); // settle onto the ground

            if (leftWheel.dofCount < 1 || rightWheel.dofCount < 1)
                throw new InvalidOperationException(
                    "EDITMODE_SIM_UNSUPPORTED: wheel joints report zero DOFs after Physics.Simulate — " +
                    "the articulation was never built in edit mode.");

            Vector3 startPosition = rootBody.transform.position;
            float leftStartAngle = leftWheel.jointPosition[0];
            float rightStartAngle = rightWheel.jointPosition[0];

            // 2160 deg/s = 360 RPM, the sim's standard drivetrain speed. Same sign on both
            // sides drives the testbot straight (its wheel axes are authored for that).
            leftWheel.SetDriveTargetVelocity(ArticulationDriveAxis.X, 2160f);
            rightWheel.SetDriveTargetVelocity(ArticulationDriveAxis.X, 2160f);
            for (int i = 0; i < 300; i++) Physics.Simulate(0.01f);

            Vector3 endPosition = rootBody.transform.position;
            Vector3 planar = endPosition - startPosition;
            planar.y = 0f;
            float wheelTravel = Mathf.Abs(leftWheel.jointPosition[0] - leftStartAngle) +
                                Mathf.Abs(rightWheel.jointPosition[0] - rightStartAngle);
            bool hasNaN = float.IsNaN(endPosition.x) || float.IsNaN(endPosition.y) || float.IsNaN(endPosition.z);

            // NaN wheel readings fail the NaN check below, not this one (NaN comparisons are false).
            if (wheelTravel < 1e-4f)
                throw new InvalidOperationException(
                    "EDITMODE_SIM_UNSUPPORTED: wheel jointPositions did not change over 300 driven steps — " +
                    "edit-mode articulation simulation appears inert; validate in play mode instead.");
            if (hasNaN)
                throw new InvalidOperationException(
                    $"URDF batch validation FAILED: robot position became NaN ({endPosition}) — physics blew up.");
            if (planar.magnitude <= 1f)
                throw new InvalidOperationException(
                    $"URDF batch validation FAILED: planar displacement {planar.magnitude:F3} units <= 1 " +
                    $"(wheels turned {wheelTravel:F2} rad) — robot spun without driving.");

            Debug.Log($"URDF batch validation PASSED: testbot drove {planar.magnitude:F2} units in 3 s " +
                      $"(wheels turned {wheelTravel:F1} rad), no NaN.");
        }
        finally
        {
            CleanupBatchImport(previousSimulationMode, catalogEntryId, hadCatalogEntry);
        }
    }

    // Headless end-to-end validation of the MECHANISM pipeline for -executeMethod: imports
    // Assets/TestRobots/testbot_mech.urdf (testbot + a revolute arm + a prismatic piston),
    // post-processes it, and proves in edit-mode physics that the non-wheel joints were found,
    // wired, and actually move: the arm under its MotorActuator, the piston under its
    // PneumaticActuator toggle. Throws (nonzero exit) on failure.
    [MenuItem("Tools/RoboSim/Validate/Validate URDF Mechanisms", false, 64)]
    private static void ValidateMechanismsFromMenu() =>
        RunFromMenu("Validate URDF Mechanisms", RunBatchValidateMechanisms);

    public static void RunBatchValidateMechanisms()
    {
        const string urdfAssetPath = "Assets/TestRobots/testbot_mech.urdf";
        const string catalogEntryId = "testbot-mech";

        bool hadCatalogEntry = RoboSimPaths.HasCatalogEntry(catalogEntryId);
        SimulationMode previousSimulationMode = Physics.simulationMode;
        try
        {
            GameObject robot = ImportUrdfIntoScratchScene(urdfAssetPath);
            ValidationUtil.CreateGroundPlane();

            // massFromGeometry off: the arm-sweep/piston-toggle thresholds are tuned to the URDF's
            // authored masses.
            UrdfPostProcessor.PostProcess(robot, 10f, true, "wheel", keepUrdfInertials: false, massFromGeometry: false);
            robot.transform.position = new Vector3(0f, 1f, 0f); // ~1 unit above the ground

            // 1) Structural asserts: registry, actuators, router, catalog metadata.
            RobotMechanisms registry = robot.GetComponent<RobotMechanisms>();
            if (registry == null)
                throw new InvalidOperationException("Mechanism validation FAILED: no RobotMechanisms on the root.");
            if (registry.robotId != catalogEntryId)
                throw new InvalidOperationException(
                    $"Mechanism validation FAILED: robotId '{registry.robotId}' != '{catalogEntryId}'.");
            if (registry.mechanisms.Count != 2)
                throw new InvalidOperationException(
                    $"Mechanism validation FAILED: expected 2 mechanisms (arm motor + piston), got {registry.mechanisms.Count}.");

            RobotMechanisms.Mechanism armMech = registry.Find("arm");
            RobotMechanisms.Mechanism pistonMech = registry.Find("piston");
            if (armMech == null || armMech.type != RobotMechanisms.TypeMotor || armMech.motor == null ||
                armMech.motor.body == null)
                throw new InvalidOperationException(
                    "Mechanism validation FAILED: 'arm' is not a wired motor mechanism.");
            if (pistonMech == null || pistonMech.type != RobotMechanisms.TypePneumatic ||
                pistonMech.pneumatic == null || pistonMech.pneumatic.body == null)
                throw new InvalidOperationException(
                    "Mechanism validation FAILED: 'piston' is not a wired pneumatic mechanism.");

            PneumaticActuator piston = pistonMech.pneumatic;
            float pistonRange = piston.extendedTarget - piston.retractedTarget;
            // URDF limits 0..0.05 m must arrive x10: retracted 0, extended 0.5 world units.
            if (Mathf.Abs(piston.retractedTarget) > 0.01f || Mathf.Abs(piston.extendedTarget - 0.5f) > 0.05f)
                throw new InvalidOperationException(
                    $"Mechanism validation FAILED: piston targets [{piston.retractedTarget:F3}, " +
                    $"{piston.extendedTarget:F3}] != expected [0, 0.5] — prismatic limits not scaled.");

            ButtonRouter router = robot.GetComponent<ButtonRouter>();
            if (router == null || router.buttonActions == null ||
                router.buttonActions.Length != ControllerMapSettings.ButtonCount)
                throw new InvalidOperationException(
                    "Mechanism validation FAILED: ButtonRouter missing or button action array is the wrong size.");
            for (int i = 0; i < router.buttonActions.Length; i++)
            {
                if (router.buttonActions[i] == null)
                    throw new InvalidOperationException(
                        $"Mechanism validation FAILED: button action {(ControllerButton)i} not wired — " +
                        "is Assets/RobotControls.inputactions missing the button actions?");
            }

            RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
            RobotModelCatalog.Entry entry = catalog != null
                ? catalog.models.Find(e => e != null && e.id == catalogEntryId) : null;
            if (catalog != null && (entry == null || entry.mechanisms == null || entry.mechanisms.Count != 2))
                throw new InvalidOperationException(
                    "Mechanism validation FAILED: catalog entry is missing the 2 mechanism metadata records.");

            // 2) Edit-mode physics: the arm must sweep under its motor, the piston must toggle
            // between its endpoints — all WITHOUT Awake/Update ever running (drives are baked
            // at edit time by the post-processor; SetInput/Toggle work from serialized state).
            Physics.simulationMode = SimulationMode.Script;

            for (int i = 0; i < 100; i++) Physics.Simulate(0.01f); // settle onto the ground

            ArticulationBody armBody = armMech.motor.body;
            if (armBody.dofCount < 1)
                throw new InvalidOperationException(
                    "EDITMODE_SIM_UNSUPPORTED: arm joint reports zero DOFs after Physics.Simulate — " +
                    "the articulation was never built in edit mode.");

            float armStart = armBody.jointPosition[0];
            armMech.motor.SetInput(1f);
            for (int i = 0; i < 200; i++) Physics.Simulate(0.01f);
            float armDelta = armBody.jointPosition[0] - armStart;
            armMech.motor.SetInput(0f);
            if (float.IsNaN(armDelta))
                throw new InvalidOperationException("Mechanism validation FAILED: arm joint position became NaN.");
            if (Mathf.Abs(armDelta) < 0.3f)
                throw new InvalidOperationException(
                    $"Mechanism validation FAILED: arm swept only {armDelta:F3} rad over 2 s of full " +
                    "input — the MotorActuator drive is not moving the joint.");

            ArticulationBody pistonBody = piston.body;
            float pistonStart = pistonBody.jointPosition[0];
            piston.Toggle(); // retracted (baked start) -> extend
            for (int i = 0; i < 200; i++) Physics.Simulate(0.01f);
            float pistonExtended = pistonBody.jointPosition[0];
            if (Mathf.Abs(pistonExtended - piston.extendedTarget) > 0.2f * Mathf.Abs(pistonRange))
                throw new InvalidOperationException(
                    $"Mechanism validation FAILED: piston reached {pistonExtended:F3} after Toggle(), " +
                    $"expected ~{piston.extendedTarget:F3} — the pneumatic drive is not extending.");
            piston.Toggle(); // -> retract
            for (int i = 0; i < 200; i++) Physics.Simulate(0.01f);
            float pistonRetracted = pistonBody.jointPosition[0];
            if (Mathf.Abs(pistonRetracted - piston.retractedTarget) > 0.2f * Mathf.Abs(pistonRange))
                throw new InvalidOperationException(
                    $"Mechanism validation FAILED: piston sat at {pistonRetracted:F3} after the second " +
                    $"Toggle(), expected ~{piston.retractedTarget:F3} — the pneumatic drive is not retracting.");

            // 3) Keep-URDF-inertials mode spot check on a fresh import: the authored COM
            // (base_link <inertial> origin z=0.03 m, Unity y after frame conversion) must land
            // x10, the tensor x100, and useUrdfData must survive so play mode re-applies it.
            Physics.simulationMode = previousSimulationMode;
            GameObject robot2 = ImportUrdfIntoScratchScene(urdfAssetPath);
            UrdfPostProcessor.PostProcess(robot2, 10f, true, "wheel", keepUrdfInertials: true);
            UrdfInertial baseInertial = null;
            foreach (UrdfInertial inertial in robot2.GetComponentsInChildren<UrdfInertial>(true))
            {
                if (inertial.gameObject.name == "base_link") { baseInertial = inertial; break; }
            }
            if (baseInertial == null || !baseInertial.useUrdfData)
                throw new InvalidOperationException(
                    "Mechanism validation FAILED: keep-inertials mode lost useUrdfData on base_link.");
            if (Mathf.Abs(baseInertial.centerOfMass.magnitude - 0.3f) > 0.02f)
                throw new InvalidOperationException(
                    $"Mechanism validation FAILED: keep-inertials COM magnitude {baseInertial.centerOfMass.magnitude:F3} " +
                    "!= expected 0.3 (0.03 m x10).");
            if (baseInertial.inertiaTensor.x < 1f || baseInertial.inertiaTensor.y < 1f || baseInertial.inertiaTensor.z < 1f)
                throw new InvalidOperationException(
                    $"Mechanism validation FAILED: keep-inertials tensor {baseInertial.inertiaTensor} looks " +
                    "unscaled (authored 1x values are all < 0.07; x100 they must all exceed 1).");

            Debug.Log($"Mechanism batch validation PASSED: arm swept {armDelta:F2} rad, piston toggled " +
                      $"{pistonStart:F2} -> {pistonExtended:F2} -> {pistonRetracted:F2} " +
                      "(targets 0 / 0.5 / 0), 12 button actions wired, catalog metadata present, " +
                      "keep-inertials mode scales COM/tensor correctly.");
        }
        finally
        {
            PlayerPrefs.DeleteKey(ControllerMapSettings.PrefKey(catalogEntryId));
            CleanupBatchImport(previousSimulationMode, catalogEntryId, hadCatalogEntry);
        }
    }

    // Headless validation of the mass-from-geometry pass for -executeMethod: imports
    // Assets/TestRobots/testbot_massgeom.urdf (box-primitive links with exactly-known volumes) and
    // asserts each fallback branch — density token overriding a zero/clamped mass, default density
    // for an unrecognized name, and a genuinely-authored mass being preserved. Throws on failure.
    [MenuItem("Tools/RoboSim/Validate/Validate URDF Mass From Geometry", false, 65)]
    private static void ValidateMassFromGeometryFromMenu() =>
        RunFromMenu("Validate URDF Mass From Geometry", RunBatchValidateMassFromGeometry);

    public static void RunBatchValidateMassFromGeometry()
    {
        const string urdfAssetPath = "Assets/TestRobots/testbot_massgeom.urdf";
        const string catalogEntryId = "testbot-massgeom";

        bool hadCatalogEntry = RoboSimPaths.HasCatalogEntry(catalogEntryId);
        SimulationMode previousSimulationMode = Physics.simulationMode;
        try
        {
            GameObject robot = ImportUrdfIntoScratchScene(urdfAssetPath);
            UrdfPostProcessor.PostProcess(robot, 10f, true, "wheel", keepUrdfInertials: false, massFromGeometry: true);

            ArticulationBody polycarb = FindLinkBody(robot, "polycarb_plate");
            ArticulationBody mystery = FindLinkBody(robot, "mystery_block");
            ArticulationBody billet = FindLinkBody(robot, "billet");

            // Analytic box volumes x density. 20% tol on the geometry-derived ones absorbs mesh
            // tessellation while still catching a units/scale bug (which would be off by ~1000x);
            // the authored mass must be preserved near-exactly.
            AssertMass("polycarb_plate", polycarb, 1e-4f * 1200f, 0.20f); // token density
            AssertMass("mystery_block", mystery, 1e-3f * RobotPartClassifier.DefaultDensity, 0.20f); // default density
            AssertMass("billet", billet, 2.5f, 0.01f); // authored mass preserved

            // Inertia must have been recomputed from the colliders (not the URDF), or play mode
            // would re-apply the stale 1x tensors over our new masses.
            UrdfInertial pcInertial = polycarb.GetComponent<UrdfInertial>();
            if (pcInertial != null && pcInertial.useUrdfData)
                throw new InvalidOperationException(
                    "Mass-from-geometry validation FAILED: useUrdfData still true — inertia was not reset.");

            Debug.Log($"Mass-from-geometry validation PASSED: polycarb_plate {polycarb.mass:F3} kg (token), " +
                      $"mystery_block {mystery.mass:F3} kg (default density), billet {billet.mass:F3} kg (authored kept).");
        }
        finally
        {
            CleanupBatchImport(previousSimulationMode, catalogEntryId, hadCatalogEntry);
        }
    }

    // Headless validation of the Add/Fix Mechanism Joint tool for -executeMethod: imports
    // Assets/TestRobots/testbot_jointtool.urdf (whose arm is authored as a FIXED joint), post-
    // processes it (arm not wired), then converts the fixed arm to a revolute mechanism entirely
    // via AddMechanismJoint.Apply and asserts it registers in the registry + catalog and sweeps
    // under its motor. Throws on failure.
    [MenuItem("Tools/RoboSim/Validate/Validate URDF Joint Tool", false, 66)]
    private static void ValidateJointToolFromMenu() =>
        RunFromMenu("Validate URDF Joint Tool", RunBatchValidateJointTool);

    public static void RunBatchValidateJointTool()
    {
        const string urdfAssetPath = "Assets/TestRobots/testbot_jointtool.urdf";
        const string catalogEntryId = "testbot-jointtool";

        bool hadCatalogEntry = RoboSimPaths.HasCatalogEntry(catalogEntryId);
        SimulationMode previousSimulationMode = Physics.simulationMode;
        try
        {
            GameObject robot = ImportUrdfIntoScratchScene(urdfAssetPath);
            ValidationUtil.CreateGroundPlane();
            // massFromGeometry off so the arm stays at its authored 0.3 kg (this tests the tool).
            UrdfPostProcessor.PostProcess(robot, 10f, true, "wheel", keepUrdfInertials: false, massFromGeometry: false);
            robot.transform.position = new Vector3(0f, 1f, 0f); // ~1 unit above the ground

            RobotMechanisms registry = robot.GetComponent<RobotMechanisms>();
            if (registry == null)
                throw new InvalidOperationException("Joint-tool validation FAILED: no RobotMechanisms on the root.");
            if (registry.Find("arm") != null)
                throw new InvalidOperationException(
                    "Joint-tool validation FAILED: 'arm' is already a mechanism — the fixture should author it as fixed.");

            // Convert the fixed arm to a revolute about y, +/-90 deg, in Unity — the tool's core path.
            GameObject arm = FindLinkBody(robot, "arm").gameObject;
            AddMechanismJoint.Apply(arm, AddMechanismJoint.JointType.Revolute, Vector3.up, Vector3.zero, -90f, 90f, useUndo: false);

            RobotMechanisms.Mechanism armMech = registry.Find("arm");
            if (armMech == null || armMech.type != RobotMechanisms.TypeMotor || armMech.motor == null ||
                armMech.motor.body == null)
                throw new InvalidOperationException(
                    "Joint-tool validation FAILED: 'arm' is not a wired motor mechanism after Apply.");

            RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
            RobotModelCatalog.Entry entry = catalog != null
                ? catalog.models.Find(e => e != null && e.id == catalogEntryId) : null;
            if (catalog != null && (entry == null || entry.mechanisms == null ||
                                    entry.mechanisms.Find(m => m != null && m.id == "arm") == null))
                throw new InvalidOperationException(
                    "Joint-tool validation FAILED: catalog entry is missing the 'arm' mechanism after Apply.");

            // The tool-authored revolute must actually move under its motor.
            Physics.simulationMode = SimulationMode.Script;
            for (int i = 0; i < 100; i++) Physics.Simulate(0.01f); // settle

            ArticulationBody armBody = armMech.motor.body;
            if (armBody.dofCount < 1)
                throw new InvalidOperationException(
                    "EDITMODE_SIM_UNSUPPORTED: arm joint reports zero DOFs after Physics.Simulate — " +
                    "the articulation was never rebuilt after the joint edit.");

            float armStart = armBody.jointPosition[0];
            armMech.motor.SetInput(1f);
            for (int i = 0; i < 200; i++) Physics.Simulate(0.01f);
            float armDelta = armBody.jointPosition[0] - armStart;
            armMech.motor.SetInput(0f);
            if (float.IsNaN(armDelta))
                throw new InvalidOperationException("Joint-tool validation FAILED: arm joint position became NaN.");
            if (Mathf.Abs(armDelta) < 0.3f)
                throw new InvalidOperationException(
                    $"Joint-tool validation FAILED: the tool-authored arm swept only {armDelta:F3} rad over 2 s " +
                    "of full input — the converted revolute is not driven.");

            Debug.Log($"Joint-tool validation PASSED: a FIXED 'arm' was converted to a revolute mechanism, " +
                      $"registered in the registry + catalog, and swept {armDelta:F2} rad under its motor.");
        }
        finally
        {
            PlayerPrefs.DeleteKey(ControllerMapSettings.PrefKey(catalogEntryId));
            CleanupBatchImport(previousSimulationMode, catalogEntryId, hadCatalogEntry);
        }
    }

    // First link whose name matches; throws if absent.
    private static ArticulationBody FindLinkBody(GameObject root, string linkName)
    {
        foreach (UrdfLink link in root.GetComponentsInChildren<UrdfLink>(true))
            if (link.name == linkName) return link.GetComponent<ArticulationBody>();
        throw new InvalidOperationException($"validation FAILED: link '{linkName}' not found under '{root.name}'.");
    }

    private static void AssertMass(string name, ArticulationBody body, float expectedKg, float relTol)
    {
        if (body == null)
            throw new InvalidOperationException($"validation FAILED: '{name}' has no ArticulationBody.");
        float tol = Mathf.Max(expectedKg * relTol, 1e-4f);
        if (Mathf.Abs(body.mass - expectedKg) > tol)
            throw new InvalidOperationException(
                $"Mass-from-geometry validation FAILED: '{name}' mass {body.mass:F4} kg != expected " +
                $"{expectedKg:F4} +/- {tol:F4} kg.");
    }

    // Shared batch-import boilerplate: scratch scene + synchronous URDF import. The scratch
    // scene must exist FIRST so the importer instantiates the robot into it; the selection is
    // cleared because ImportPipelinePostCreate parents the new robot under Selection.activeObject.
    internal static GameObject ImportUrdfIntoScratchScene(string urdfAssetPath)
    {
        AssetDatabase.Refresh(); // a freshly copied .urdf must be known to the asset database
        string urdfFullPath = Path.GetFullPath(urdfAssetPath);
        if (!File.Exists(urdfFullPath))
            throw new FileNotFoundException($"URDF batch validation: '{urdfAssetPath}' not found.");

        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        Selection.activeObject = null;

        // 'unity' convex method: primitive geometry keeps its primitive colliders and no
        // VHACD decomposition runs — fully headless-safe and writes no per-hull mesh assets.
        ImportSettings settings = new ImportSettings
        {
            chosenAxis = ImportSettings.axisType.yAxis,
            convexMethod = ImportSettings.convexDecomposer.unity,
        };

        // With loadStatus=false the import coroutine never yields mid-pipeline: the first
        // MoveNext() runs init -> hierarchy build -> post-create and then yields the finished
        // robot, so this loop drives it synchronously. The null-refresh branch only matters
        // if a future package version yields while waiting on assets.
        IEnumerator<GameObject> import = UrdfRobotExtensions.Create(urdfFullPath, settings);
        GameObject robot = null;
        while (import.MoveNext())
        {
            if (import.Current != null) robot = import.Current;
            else AssetDatabase.Refresh();
        }
        if (robot == null)
            throw new InvalidOperationException("URDF batch validation FAILED: import produced no robot GameObject.");
        return robot;
    }

    // Restores sim mode, discards the scratch scene (and the robot in it) without saving,
    // deletes the assets the importer wrote next to the URDF (Materials/, meshes/ — the .urdf
    // files themselves are kept), and removes the catalog entry if this run created it.
    private static void CleanupBatchImport(SimulationMode previousSimulationMode, string catalogEntryId,
        bool hadCatalogEntry)
    {
        Physics.simulationMode = previousSimulationMode;

        if (File.Exists(RoboSimPaths.MainScene)) EditorSceneManager.OpenScene(RoboSimPaths.MainScene, OpenSceneMode.Single);
        else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        AssetDatabase.DeleteAsset("Assets/TestRobots/Materials");
        AssetDatabase.DeleteAsset("Assets/TestRobots/meshes");

        if (!hadCatalogEntry)
        {
            RobotModelCatalog catalog = RoboSimPaths.LoadRobotCatalog();
            if (catalog != null && catalog.models != null &&
                catalog.models.RemoveAll(e => e != null && e.id == catalogEntryId) > 0)
            {
                EditorUtility.SetDirty(catalog);
            }
        }
        AssetDatabase.SaveAssets();
    }
}
