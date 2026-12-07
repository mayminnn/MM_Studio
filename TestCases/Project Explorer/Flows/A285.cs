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
    [TestLinkIds("tFJ-285")]
    public class A285 : BaseTest
    {
        // Fixture: main flow "285main" calls sub-flow "285sub", whose test limits A, B and C fail
        // out through bin ports fail0, fail1 and fail2 (Result column). The call row maps those
        // ports, in order, to FailB1, FailB2, FailB3 with Result fail. A site that fails nothing in the
        // sub-flow returns to the main flow and reaches set-device, binned PassB with Result pass.
        //   Site 0 fails A -> fail0 -> FailB1 / Fail (811)
        //   Site 1 fails B -> fail1 -> FailB2 / Fail (711)
        //   Site 2 fails C -> fail2 -> FailB3 / Fail (611)
        //   Sites 3-7 fail nothing         -> PassB  / Pass (999)
        private const string FlowName = "285main";
        private const string PassBin = "PassB";
        private static readonly string[] Tests = { "A", "B", "C" };
        private static readonly string[] BinPorts = { "fail0", "fail1", "fail2" };
        private static readonly string[] FailBins = { "FailB1", "FailB2", "FailB3" };

        private static readonly SiteExpectation[] Expected =
        {
            new SiteExpectation(0, "A", "fail0", "FailB1", "Fail", 811),
            new SiteExpectation(1, "B", "fail1", "FailB2", "Fail", 711),
            new SiteExpectation(2, "C", "fail2", "FailB3", "Fail", 611),
            new SiteExpectation(3, null, null, PassBin, "Pass", 999),
            new SiteExpectation(4, null, null, PassBin, "Pass", 999),
            new SiteExpectation(5, null, null, PassBin, "Pass", 999),
            new SiteExpectation(6, null, null, PassBin, "Pass", 999),
            new SiteExpectation(7, null, null, PassBin, "Pass", 999),
        };

        private UIAssistant _assistant = null!;
        private PSPage _psPage = null!;
        private ProjectExplorerPane _projectExplorer = null!;
        private Flow _flowPage = null!;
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

            // Step 1: navigate to Flows and open the main flow "285main"
            _projectExplorer.OpenPage("Flows", FlowName);

            _flowPage = new Flow(mainWindow, _assistant, FlowName);
            _dc = new DatalogClient(mainWindow, _assistant);
        }

        [TestMethod]
        public void Validate_Flow_285_SubFlow_BinPort_Binning()
        {
            // Step 4: validate
            _flowPage.ClickValidate();

            bool validated = Retry.WhileFalse(
                () => _flowPage.VerifyValidationSuccessLog("has successfully completed"),
                TimeSpan.FromSeconds(10),
                TimeSpan.FromMilliseconds(500)).Result;

            Assert.IsTrue(validated, $"Flow '{FlowName}' validation did not complete successfully");

            // Step 5: copy the flow sheet, Start Debug and save the datalog (A95)
            DatalogResult result = A95.RunAndCapture(
                _flowPage, _dc, ProjectName, Version, nameof(A285), FlowName);

            A96.PrintCapture(ProjectName, Version, nameof(A285), FlowName);

            FlowSheetData mainSheet = FlowSheetStorage.Load(
                FlowSheetStorage.FindLatest(ProjectName, Version, nameof(A285), FlowName)
                    ?? throw new AssertFailedException($"Flow sheet capture for '{FlowName}' was not saved"));

            // Save the called sub-flow's sheet too, for the fixture check and A98
            string[] subFlows = A95.SaveCalledFlowSheets(_projectExplorer, AppManager.MainWindow, _assistant,
                ProjectName, Version, nameof(A285), mainSheet);

            // Steps 2-3: both sheets are configured as the test case describes
            FlowSheetRow callRow = AssertMainFlowFixture(mainSheet);
            string subFlowName = callRow.Parameter.Trim();

            Assert.IsTrue(subFlows.Contains(subFlowName, StringComparer.OrdinalIgnoreCase),
                $"Sub-flow '{subFlowName}' called by '{FlowName}' was not saved");

            FlowSheetData subSheet = FlowSheetStorage.Load(
                FlowSheetStorage.FindLatest(ProjectName, Version, nameof(A285), subFlowName)
                    ?? throw new AssertFailedException($"Flow sheet capture for sub-flow '{subFlowName}' was not saved"));

            AssertSubFlowFixture(subSheet, subFlowName);

            // Step 6: verify the Datalog Client
            AssertSiteResults(result, subFlowName);

            // Datalog is consistent (A97) and matches the bin port-aware flow simulation (A98)
            A97.ValidateCapture(ProjectName, Version, nameof(A285), FlowName);
            A98.CompareCapture(ProjectName, Version, nameof(A285), FlowName, subFlows);

            Console.WriteLine("-----------------------------------------------");
            Console.WriteLine("|   A285 SUB-FLOW BIN PORT BINNING PASSED     |");
            Console.WriteLine("-----------------------------------------------");

            Cleanup();
        }

        // Each site must end with the expected bin name and STATUS. The failing test of a site must
        // read out of limits in the sub-flow and every other test it ran must be within limits
        private static void AssertSiteResults(DatalogResult result, string subFlowName)
        {
            int siteCount = result.Summary.BinName.Count;

            Assert.AreEqual(Expected.Length, siteCount,
                $"Flow '{FlowName}' should run on {Expected.Length} sites, but the datalog has {siteCount}");

            List<TestLimitResult> limits = Tests
                .Select(t => FindSubFlowLimit(result, t, subFlowName))
                .ToList();

            var issues = new List<string>();

            foreach (SiteExpectation exp in Expected)
            {
                int index = exp.Site;
                string bin = result.Summary.BinName[index];
                string status = At(result.Summary.Status, index) ?? "";
                int? hardBin = AtInt(result.Summary.HardBin, index);
                int? softBin = AtInt(result.Summary.SoftBin, index);
                int? dut = AtInt(result.Summary.DUT, index);

                string route = exp.FailedTest == null
                    ? "passed the sub-flow, returned to main flow"
                    : $"failed {exp.FailedTest} -> bin port {exp.BinPort}, returned to main flow";

                Console.WriteLine($"Site {exp.Site} (DUT {dut}): {route} -> expected '{exp.BinName}' / {exp.Status}; " +
                                  $"datalog '{bin}' / '{status}' / HB {hardBin} SB {softBin}");

                if (!A224.BinMatches(bin, exp.BinName))
                    issues.Add($"site {exp.Site}: BIN NAME '{bin}', expected '{exp.BinName}'");

                if (!string.Equals(status, exp.Status, StringComparison.OrdinalIgnoreCase))
                    issues.Add($"site {exp.Site}: STATUS '{status}', expected '{exp.Status}'");

                if (hardBin != exp.Bin)
                    issues.Add($"site {exp.Site}: HARDBIN {hardBin}, expected {exp.Bin}");

                if (softBin != exp.Bin)
                    issues.Add($"site {exp.Site}: SOFTBIN {softBin}, expected {exp.Bin}");

                // Readings: every test up to the failed one (or all of them), none after, because
                // the bin port returns the site to the main flow straight away
                int lastRun = exp.FailedTest == null ? Tests.Length - 1 : Array.IndexOf(Tests, exp.FailedTest);

                for (int i = 0; i < Tests.Length; i++)
                {
                    double value = SiteValue(limits[i], index);
                    bool failsHere = string.Equals(Tests[i], exp.FailedTest, StringComparison.OrdinalIgnoreCase);
                    bool shouldRun = i <= lastRun;

                    if (shouldRun && double.IsNaN(value))
                    {
                        issues.Add($"site {exp.Site}: has no reading for {Tests[i]} in '{subFlowName}', but should have run it");
                        continue;
                    }

                    if (!shouldRun && !double.IsNaN(value))
                    {
                        issues.Add($"site {exp.Site}: failed {exp.FailedTest} and should have returned through " +
                                   $"{exp.BinPort}, but still ran {Tests[i]} ({value})");
                        continue;
                    }

                    if (!shouldRun)
                        continue;

                    bool within = Within(limits[i], value);

                    if (failsHere && within)
                        issues.Add($"site {exp.Site}: {Tests[i]} = {value} is within limits, expected it to fail");

                    if (!failsHere && !within)
                        issues.Add($"site {exp.Site}: {Tests[i]} = {value} is out of limits, expected it to pass");
                }
            }

            Assert.IsFalse(issues.Any(),
                $"Flow '{FlowName}' did not bin as expected (a sub-flow fail through bin port failN must be " +
                $"binned as the Nth Fail Bin of the call row with STATUS Fail; a site passing the sub-flow " +
                $"must be binned {PassBin} with STATUS Pass):\n" +
                string.Join("\n", issues));
        }

        // Fixture guard, main flow: call <sub-flow> with Fail Bin FailB1,FailB2,FailB3 and Result
        // fail, then set-device with Pass Bin PassB and Result pass, then return
        private static FlowSheetRow AssertMainFlowFixture(FlowSheetData sheet)
        {
            List<FlowSheetRow> rows = sheet.Rows.Where(r => !string.IsNullOrWhiteSpace(r.Command)).ToList();

            int callIndex = rows.FindIndex(r => Is(r.Command, "call"));

            if (callIndex < 0)
                Assert.Fail($"Fixture changed: flow '{FlowName}' has no call row");

            FlowSheetRow callRow = rows[callIndex];

            if (string.IsNullOrWhiteSpace(callRow.Parameter))
                Assert.Fail($"Fixture changed: the call row in '{FlowName}' names no sub-flow");

            string[] callFailBins = (callRow.FailBin ?? "")
                .Split(',')
                .Select(b => b.Trim())
                .Where(b => b.Length > 0)
                .ToArray();

            if (!callFailBins.SequenceEqual(FailBins, StringComparer.OrdinalIgnoreCase))
                Assert.Fail($"Fixture changed: call row Fail Bin is '{callRow.FailBin}', " +
                            $"expected '{string.Join(",", FailBins)}'");

            if (!Is(callRow.Result, "fail"))
                Assert.Fail($"Fixture changed: call row Result is '{callRow.Result}', expected 'fail'");

            int setDeviceIndex = rows.FindIndex(callIndex + 1, r => Is(r.Command, "set-device"));

            if (setDeviceIndex < 0)
                Assert.Fail($"Fixture changed: flow '{FlowName}' has no set-device row after the call");

            FlowSheetRow setDevice = rows[setDeviceIndex];

            if (!Is(setDevice.PassBin, PassBin))
                Assert.Fail($"Fixture changed: set-device Pass Bin is '{setDevice.PassBin}', expected '{PassBin}'");

            if (!Is(setDevice.Result, "pass"))
                Assert.Fail($"Fixture changed: set-device Result is '{setDevice.Result}', expected 'pass'");

            if (rows.FindIndex(setDeviceIndex + 1, r => Is(r.Command, "return")) < 0)
                Assert.Fail($"Fixture changed: flow '{FlowName}' has no return row after set-device");

            return callRow;
        }

        // Fixture guard, sub-flow: test-limit rows A, B, C in order, each with its Fail Bin
        // (FailB1-3) and a bin port in the Result column (fail0-2), ending with return
        private static void AssertSubFlowFixture(FlowSheetData sheet, string subFlowName)
        {
            List<FlowSheetRow> limitRows = sheet.Rows
                .Where(r => Is(r.Command, "test-limit") && !string.IsNullOrWhiteSpace(r.TestName))
                .ToList();

            string[] sheetTests = limitRows.Select(r => r.TestName.Trim()).ToArray();
            string[] sheetPorts = limitRows.Select(r => r.Result?.Trim() ?? "").ToArray();
            string[] sheetFailBins = limitRows.Select(r => r.FailBin?.Trim() ?? "").ToArray();

            if (!sheetTests.SequenceEqual(Tests, StringComparer.OrdinalIgnoreCase))
                Assert.Fail($"Fixture changed: sub-flow '{subFlowName}' test limits are " +
                            $"[{string.Join(", ", sheetTests)}], expected [{string.Join(", ", Tests)}]");

            if (!sheetPorts.SequenceEqual(BinPorts, StringComparer.OrdinalIgnoreCase))
                Assert.Fail($"Fixture changed: sub-flow '{subFlowName}' bin ports (Result) are " +
                            $"[{string.Join(", ", sheetPorts)}], expected [{string.Join(", ", BinPorts)}]");

            if (!sheetFailBins.SequenceEqual(FailBins, StringComparer.OrdinalIgnoreCase))
                Assert.Fail($"Fixture changed: sub-flow '{subFlowName}' Fail Bins are " +
                            $"[{string.Join(", ", sheetFailBins)}], expected [{string.Join(", ", FailBins)}]");

            if (!sheet.Rows.Any(r => Is(r.Command, "return")))
                Assert.Fail($"Fixture changed: sub-flow '{subFlowName}' has no return row");
        }

        // The run of the test inside the called sub-flow ("285main>case9"), falling back to a
        // capture without a flow path
        private static TestLimitResult FindSubFlowLimit(DatalogResult result, string testName, string subFlowName)
        {
            List<TestLimitResult> named = result.TestLimits
                .Where(x => string.Equals(x.Name, testName, StringComparison.OrdinalIgnoreCase))
                .ToList();

            return named.FirstOrDefault(x =>
                       !string.IsNullOrEmpty(x.FlowPath) &&
                       x.FlowPath.EndsWith(">" + subFlowName, StringComparison.OrdinalIgnoreCase))
                   ?? named.FirstOrDefault(x => string.IsNullOrEmpty(x.FlowPath))
                   ?? throw new AssertFailedException(
                       $"{testName} not found in the datalog of sub-flow '{subFlowName}' (called from '{FlowName}')");
        }

        private static bool Is(string? value, string expected)
        {
            return string.Equals(value?.Trim(), expected, StringComparison.OrdinalIgnoreCase);
        }

        private static string? At(List<string> list, int i) => i < list.Count ? list[i] : null;

        private static int? AtInt(List<int> list, int i) => i < list.Count ? list[i] : (int?)null;

        private static double SiteValue(TestLimitResult test, int site)
        {
            return site < test.SiteValues.Count ? test.SiteValues[site] : double.NaN;
        }

        private static bool Within(TestLimitResult test, double value)
        {
            return value >= test.LowLimit && value <= test.HighLimit;
        }

        private sealed class SiteExpectation
        {
            public int Site { get; }
            public string? FailedTest { get; }
            public string? BinPort { get; }
            public string BinName { get; }
            public string Status { get; }
            public int Bin { get; }

            public SiteExpectation(int site, string? failedTest, string? binPort, string binName, string status, int bin)
            {
                Bin = bin;
                Site = site;
                FailedTest = failedTest;
                BinPort = binPort;
                BinName = binName;
                Status = status;
            }
        }
    }
}
