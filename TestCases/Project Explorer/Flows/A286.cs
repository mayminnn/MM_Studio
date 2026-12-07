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
    [TestLinkIds("tFJ-286")]
    public class A286 : BaseTest
    {
        // Fixture: main flow "286main" calls a sub-flow whose three tests fail out through bin
        // ports fail0, fail1 and fail2 (Result column), then return. The call row maps those ports
        // to FailB1, FailB2, FailB3 but its Result is EMPTY, so a failing site is not ended by the
        // call: it returns to the main flow, reaches set-device and is re-binned PassB / pass.
        //   Site 0 fails test 1 -> fail0 -> back to main -> PassB / Pass (999)   [bin-hist 111,999]
        //   Site 1 fails test 2 -> fail1 -> back to main -> PassB / Pass (999)   [bin-hist 222,999]
        //   Site 2 fails test 3 -> fail2 -> back to main -> PassB / Pass (999)   [bin-hist 333,999]
        //   Other sites fail nothing          -> PassB / Pass (999)              [bin-hist 999]
        private const string FlowName = "286main";
        private const string PassBin = "PassB";
        private const int PassBinNumber = 999;
        private const int MinSites = 4;
        private static readonly string[] BinPorts = { "fail0", "fail1", "fail2" };
        private static readonly string[] FailBins = { "FailB1", "FailB2", "FailB3" };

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

            // Step 1: navigate to Flows and open the main flow "286main"
            _projectExplorer.OpenPage("Flows", FlowName);

            _flowPage = new Flow(mainWindow, _assistant, FlowName);
            _dc = new DatalogClient(mainWindow, _assistant);
        }

        [TestMethod]
        public void Validate_Flow_286_SubFlow_Return_To_Main_PassB()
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
                _flowPage, _dc, ProjectName, Version, nameof(A286), FlowName);

            A96.PrintCapture(ProjectName, Version, nameof(A286), FlowName);

            FlowSheetData mainSheet = FlowSheetStorage.Load(
                FlowSheetStorage.FindLatest(ProjectName, Version, nameof(A286), FlowName)
                    ?? throw new AssertFailedException($"Flow sheet capture for '{FlowName}' was not saved"));

            // Save the called sub-flow's sheet too, for the fixture check and A98
            string[] subFlows = A95.SaveCalledFlowSheets(_projectExplorer, AppManager.MainWindow, _assistant,
                ProjectName, Version, nameof(A286), mainSheet);

            // Steps 2-3: both sheets are configured as the test case describes
            FlowSheetRow callRow = AssertMainFlowFixture(mainSheet);
            string subFlowName = callRow.Parameter.Trim();

            Assert.IsTrue(subFlows.Contains(subFlowName, StringComparer.OrdinalIgnoreCase),
                $"Sub-flow '{subFlowName}' called by '{FlowName}' was not saved");

            FlowSheetData subSheet = FlowSheetStorage.Load(
                FlowSheetStorage.FindLatest(ProjectName, Version, nameof(A286), subFlowName)
                    ?? throw new AssertFailedException($"Flow sheet capture for sub-flow '{subFlowName}' was not saved"));

            string[] tests = AssertSubFlowFixture(subSheet, subFlowName);

            // Step 6: every site is binned PassB in the Datalog Client
            AssertSiteResults(result, tests, subFlowName);

            // A97 is deliberately not run here: its validator does not know the flow, so it treats any
            // out-of-limit reading as STATUS Fail. In this flow sites 0-2 fail inside the sub-flow but
            // set-device in the main flow overrides that to PassB / Pass, which AssertSiteResults
            // already checks reading by reading.
            // Datalog matches the bin port-aware flow simulation (A98)
            A98.CompareCapture(ProjectName, Version, nameof(A286), FlowName, subFlows);

            // Steps 7-10 (Watch Window > Sites > bin-hist) are not automated yet: there is no
            // Watch Window component in Automation. Expected bin history per site:
            //   site 0: 111, 999   site 1: 222, 999   site 2: 333, 999   other sites: 999
            // TODO: add a WatchWindow component and assert the bin-hist entries here.

            Console.WriteLine("-----------------------------------------------");
            Console.WriteLine("|  A286 SUB-FLOW RETURN TO MAIN PASSB PASSED  |");
            Console.WriteLine("-----------------------------------------------");

            Cleanup();
        }

        // Every site must end PassB / Pass / 999. Site N (N < 3) must fail the Nth sub-flow test,
        // pass the ones before it and run none after it (the bin port returns it to the main flow);
        // the other sites must run and pass all of them
        private static void AssertSiteResults(DatalogResult result, string[] tests, string subFlowName)
        {
            int siteCount = result.Summary.BinName.Count;

            Assert.IsGreaterThanOrEqualTo(MinSites, siteCount,
                $"Flow '{FlowName}' should run on at least {MinSites} sites, but the datalog has {siteCount}");

            List<TestLimitResult> limits = tests
                .Select(t => FindSubFlowLimit(result, t, subFlowName))
                .ToList();

            var issues = new List<string>();

            for (int site = 0; site < siteCount; site++)
            {
                int? failIndex = site < tests.Length ? site : (int?)null;
                string bin = result.Summary.BinName[site];
                string status = At(result.Summary.Status, site) ?? "";
                int? hardBin = AtInt(result.Summary.HardBin, site);
                int? softBin = AtInt(result.Summary.SoftBin, site);
                int? dut = AtInt(result.Summary.DUT, site);

                string route = failIndex == null
                    ? "passed the sub-flow, returned to main flow"
                    : $"failed {tests[failIndex.Value]} -> bin port {BinPorts[failIndex.Value]}, returned to main flow";

                Console.WriteLine($"Site {site} (DUT {dut}): {route} -> expected '{PassBin}' / Pass; " +
                                  $"datalog '{bin}' / '{status}' / HB {hardBin} SB {softBin}");

                if (!A224.BinMatches(bin, PassBin))
                    issues.Add($"site {site}: BIN NAME '{bin}', expected '{PassBin}'");

                if (!string.Equals(status, "Pass", StringComparison.OrdinalIgnoreCase))
                    issues.Add($"site {site}: STATUS '{status}', expected 'Pass'");

                if (hardBin != PassBinNumber)
                    issues.Add($"site {site}: HARDBIN {hardBin}, expected {PassBinNumber}");

                if (softBin != PassBinNumber)
                    issues.Add($"site {site}: SOFTBIN {softBin}, expected {PassBinNumber}");

                int lastRun = failIndex ?? tests.Length - 1;

                for (int i = 0; i < tests.Length; i++)
                {
                    double value = SiteValue(limits[i], site);
                    bool failsHere = i == failIndex;
                    bool shouldRun = i <= lastRun;

                    if (shouldRun && double.IsNaN(value))
                    {
                        issues.Add($"site {site}: has no reading for {tests[i]} in '{subFlowName}', but should have run it");
                        continue;
                    }

                    if (!shouldRun && !double.IsNaN(value))
                    {
                        issues.Add($"site {site}: failed {tests[failIndex!.Value]} and should have returned through " +
                                   $"{BinPorts[failIndex.Value]}, but still ran {tests[i]} ({value})");
                        continue;
                    }

                    if (!shouldRun)
                        continue;

                    bool within = Within(limits[i], value);

                    if (failsHere && within)
                        issues.Add($"site {site}: {tests[i]} = {value} is within limits, expected it to fail");

                    if (!failsHere && !within)
                        issues.Add($"site {site}: {tests[i]} = {value} is out of limits, expected it to pass");
                }
            }

            Assert.IsFalse(issues.Any(),
                $"Flow '{FlowName}' did not bin as expected (the call row has no Result, so a site that fails " +
                $"the sub-flow through a bin port must return to the main flow and be binned {PassBin} " +
                $"with STATUS Pass by set-device):\n" +
                string.Join("\n", issues));
        }

        // Fixture guard, main flow: call <sub-flow> with Fail Bin FailB1,FailB2,FailB3 and an EMPTY
        // Result, then set-device with Pass Bin PassB and Result pass, then return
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

            if (!string.IsNullOrWhiteSpace(callRow.Result))
                Assert.Fail($"Fixture changed: call row Result is '{callRow.Result}', expected it to be empty " +
                            $"(with a Result the call would end the failing sites, which is A285)");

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

        // Fixture guard, sub-flow: exactly three test rows (test or test-limit) carry a bin port in
        // their Result column, fail0, fail1, fail2 in order, and the sheet ends with return. Other
        // test rows without a Result (e.g. OpenShort, RunPattern) are setup and are ignored.
        // Returns the names of the bin-port tests in order
        private static string[] AssertSubFlowFixture(FlowSheetData sheet, string subFlowName)
        {
            // A "test" row may name its test only in Parameter (e.g. "test testA")
            List<FlowSheetRow> testRows = sheet.Rows
                .Where(r => (Is(r.Command, "test") || Is(r.Command, "test-limit"))
                            && !string.IsNullOrWhiteSpace(RowTestName(r))
                            && !string.IsNullOrWhiteSpace(r.Result))
                .ToList();

            string[] sheetTests = testRows.Select(RowTestName).ToArray();
            string[] sheetPorts = testRows.Select(r => r.Result.Trim()).ToArray();

            if (sheetTests.Length != BinPorts.Length)
                Assert.Fail($"Fixture changed: sub-flow '{subFlowName}' has {sheetTests.Length} tests with a " +
                            $"bin port in Result [{string.Join(", ", testRows.Select(r => RowTestName(r) + "=" + r.Result.Trim()))}], " +
                            $"expected {BinPorts.Length} ({string.Join(", ", BinPorts)})");

            if (!sheetPorts.SequenceEqual(BinPorts, StringComparer.OrdinalIgnoreCase))
                Assert.Fail($"Fixture changed: sub-flow '{subFlowName}' bin ports (Result) are " +
                            $"[{string.Join(", ", sheetPorts)}], expected [{string.Join(", ", BinPorts)}]");

            if (!sheet.Rows.Any(r => Is(r.Command, "return")))
                Assert.Fail($"Fixture changed: sub-flow '{subFlowName}' has no return row");

            return sheetTests;
        }

        // The run of the test inside the called sub-flow ("286main>case9"), falling back to a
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

        private static string RowTestName(FlowSheetRow row)
        {
            return !string.IsNullOrWhiteSpace(row.TestName) ? row.TestName.Trim() : (row.Parameter ?? "").Trim();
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
    }
}
