using Automation.Components;
using Automation.Core;
using Automation.Models;
using Automation.Pages;
using FlaUI.Core.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Linq;
using Test_Cases.Attributes;
using Test_Cases.Login;

namespace Test_Cases.Project_Explorer.Flows
{
    [TestClass]
    [TestTags("Project_Explorer", "Flows", "Positive", "Functional_Test", "Automated", "1.0")]
    [TestLinkIds("tFJ-226")]
    public class A226 : BaseTest
    {
        // Fail Bin mapping: each site is binned by a different test-limit row of the sheet, so the
        // datalog shows every Fail Bin's name with its HARDBIN / SOFTBIN from the bin sheet.
        // The Pass Bin half of the mapping is A514.
        //
        // Fixture "Fail_Bin_Mapping": 8 test-limit RunPattern rows, limits 1..8 to 8, Fail Bin FailB1..FailB8,
        // Result fail. Site N fails row N+1 and is binned FailB(N+1), STATUS Fail.
        //
        // The expected numbers are the test case's expected Datalog (step 5)
        private const string FailFlowName = "Fail_Bin_Mapping";

        private static readonly BinExpectation[] FailExpected =
        {
            new BinExpectation("FailB1", 103, 102),
            new BinExpectation("FailB2", 105, 104),
            new BinExpectation("FailB3", 107, 106),
            new BinExpectation("FailB4", 109, 108),
            new BinExpectation("FailB5", 111, 110),
            new BinExpectation("FailB6", 101, 101),
            new BinExpectation("FailB7", 122, 122),
            new BinExpectation("FailB8", 133, 133),
        };

        private UIAssistant _assistant = null!;
        private PSPage _psPage = null!;
        private ProjectExplorerPane _projectExplorer = null!;
        private DatalogClient _dc = null!;

        [TestInitialize]
        public void Start()
        {
            _assistant = new UIAssistant(AppManager.Automation);

            var mainWindow = AppManager.MainWindow;

            _psPage = new PSPage(mainWindow, _assistant);
            _psPage.OpenDesignPage();

            var ribbon = new RibbonPane(mainWindow, _assistant);
            ribbon.ClickRibbonButton("Open Project");

            var openProjectWindow =
                _assistant.FindByAutomationId(mainWindow, "OpenProjectForm");

            var openDialog =
                new OpenProjectDialog(openProjectWindow, _assistant);

            openDialog.OpenProject(ProjectName, Version);

            _projectExplorer =
                new ProjectExplorerPane(mainWindow, _assistant);

            _dc = new DatalogClient(mainWindow, _assistant);
        }

        // Steps 1-5: Fail Bin mapping
        [TestMethod]
        public void Verify_Fail_Bin_Mapping()
        {
            RunAndVerify(FailFlowName, "Fail", FailExpected, r => r.FailBin);

            Console.WriteLine("-----------------------------------------------");
            Console.WriteLine("|      A226 FAIL BIN MAPPING PASSED           |");
            Console.WriteLine("-----------------------------------------------");

            Cleanup();
        }

        private void RunAndVerify(string flowName, string expectedStatus, BinExpectation[] expected,
            Func<FlowSheetRow, string> binColumn)
        {
            // Step 1: open the flow sheet
            _projectExplorer.OpenPage("Flows", flowName);
            var flowPage = new Flow(AppManager.MainWindow, _assistant, flowName);

            // Step 3: validate
            flowPage.ClickValidate();

            bool validated = Retry.WhileFalse(
                () => flowPage.VerifyValidationSuccessLog("has successfully completed"),
                TimeSpan.FromSeconds(10),
                TimeSpan.FromMilliseconds(500)).Result;

            Assert.IsTrue(validated, $"Flow '{flowName}' validation did not complete successfully");

            // Step 4: Start Debug and capture the datalog
            DatalogResult result = A95.RunAndCapture(
                flowPage, _dc, ProjectName, Version, nameof(A226), flowName);

            A96.PrintCapture(ProjectName, Version, nameof(A226), flowName);

            FlowSheetData sheet = FlowSheetStorage.Load(
                FlowSheetStorage.FindLatest(ProjectName, Version, nameof(A226), flowName)
                    ?? throw new AssertFailedException($"Flow sheet capture for '{flowName}' was not saved"));

            // Step 2: the sheet bins its rows in the expected order
            AssertFixture(sheet, flowName, expected, binColumn);

            // Step 5: STATUS, HARDBIN, SOFTBIN and BIN NAME of every site
            AssertSiteBins(result, flowName, expectedStatus, expected);
        }

        private static void AssertSiteBins(DatalogResult result, string flowName, string expectedStatus,
            BinExpectation[] expected)
        {
            int siteCount = result.Summary.BinName.Count;

            Assert.AreEqual(expected.Length, siteCount,
                $"Flow '{flowName}' should run on {expected.Length} sites, but the datalog has {siteCount}");

            var issues = new List<string>();

            for (int site = 0; site < expected.Length; site++)
            {
                BinExpectation exp = expected[site];

                string bin = result.Summary.BinName[site];
                string status = At(result.Summary.Status, site) ?? "";
                int? hardBin = AtInt(result.Summary.HardBin, site);
                int? softBin = AtInt(result.Summary.SoftBin, site);

                Console.WriteLine($"Site {site}: expected {expectedStatus} / HB {exp.HardBin} / SB {exp.SoftBin} / '{exp.BinName}'; " +
                                  $"datalog {status} / HB {hardBin} / SB {softBin} / '{bin}'");

                if (!string.Equals(status, expectedStatus, StringComparison.OrdinalIgnoreCase))
                    issues.Add($"site {site}: STATUS '{status}', expected '{expectedStatus}'");

                if (hardBin != exp.HardBin)
                    issues.Add($"site {site}: HARDBIN {hardBin}, expected {exp.HardBin}");

                if (softBin != exp.SoftBin)
                    issues.Add($"site {site}: SOFTBIN {softBin}, expected {exp.SoftBin}");

                if (!A224.BinMatches(bin, exp.BinName))
                    issues.Add($"site {site}: BIN NAME '{bin}', expected '{exp.BinName}'");
            }

            Assert.IsFalse(issues.Any(),
                $"Flow '{flowName}' bin mapping does not match the expected Datalog:\n" +
                string.Join("\n", issues));
        }

        // Fixture guard: the sheet's test-limit rows carry the expected bins, in site order, in
        // the Fail Bin column, and the sheet ends with return
        private static void AssertFixture(FlowSheetData sheet, string flowName, BinExpectation[] expected,
            Func<FlowSheetRow, string> binColumn)
        {
            string[] sheetBins = sheet.Rows
                .Where(r => Is(r.Command, "test-limit"))
                .Select(r => binColumn(r)?.Trim() ?? "")
                .ToArray();

            string[] expectedBins = expected.Select(e => e.BinName).ToArray();

            if (!sheetBins.SequenceEqual(expectedBins, StringComparer.OrdinalIgnoreCase))
                Assert.Fail($"Fixture changed: '{flowName}' test-limit rows bin to " +
                            $"[{string.Join(", ", sheetBins)}], expected [{string.Join(", ", expectedBins)}]");

            if (!sheet.Rows.Any(r => Is(r.Command, "return")))
                Assert.Fail($"Fixture changed: '{flowName}' has no return row");
        }

        private static bool Is(string? value, string expected)
        {
            return string.Equals(value?.Trim(), expected, StringComparison.OrdinalIgnoreCase);
        }

        private static string? At(List<string> list, int i) => i < list.Count ? list[i] : null;

        private static int? AtInt(List<int> list, int i) => i < list.Count ? list[i] : (int?)null;

        private sealed class BinExpectation
        {
            public string BinName { get; }
            public int HardBin { get; }
            public int SoftBin { get; }

            public BinExpectation(string binName, int hardBin, int softBin)
            {
                BinName = binName;
                HardBin = hardBin;
                SoftBin = softBin;
            }
        }
    }
}
