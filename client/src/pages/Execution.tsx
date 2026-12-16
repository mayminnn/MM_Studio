import { useEffect, useMemo, useState } from "react";
import type { Key } from "react";
import { Table, Tag, Spin, Select, Space, Button, Modal, Radio, message } from "antd";
import { SaveOutlined } from "@ant-design/icons";
import axios from "axios";
import { useNavigate, useSearchParams } from "react-router-dom";
import { wasNotRun } from "../utils/resultStatus";
import { formatDuration } from "../utils/duration";
import { saveFile } from "../utils/saveFile";

type TestRunResult = {
  id: string;
  runId: string;
  suiteName: string;
  className: string;
  displayName: string;
  status: string;
  output: string;
  error: string;
  executedAt: string;
  durationMs?: number;
  installerVersion?: string;
  projectName?: string;
  version?: string;
};

// Same label the Reports API uses for results saved before installer version was captured
const UNSPECIFIED = "(unspecified)";

const installerOf = (r: { installerVersion?: string }) => r.installerVersion?.trim() || UNSPECIFIED;

type ExecutionGroup = {
  runId: string;
  suiteName: string;
  installerVersion: string;
  projectName: string;
  version: string;
  executedAt: string;
  // Sum of the run's test durations
  durationMs: number;
  total: number;
  passed: number;
  failed: number;
  notRun: number;
};

type SaveFormat = "json" | "csv";

const csvCell = (value: unknown) => `"${String(value ?? "").replace(/"/g, '""')}"`;

// e.g. 20261209_1435, for file names
const fileStamp = (d = new Date()) => {
  const p = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}_${p(d.getHours())}${p(d.getMinutes())}`;
};

const safeFileName = (s: string) => s.replace(/[\\/:*?"<>|]+/g, "_").trim() || "Execution";

// Full results of each selected run, with its summary: everything needed to review it offline
const toJson = (runs: ExecutionGroup[], results: TestRunResult[]) =>
  JSON.stringify(
    {
      exportedAt: new Date().toISOString(),
      runs: runs.map(run => ({
        ...run,
        results: results.filter(r => r.runId === run.runId),
      })),
    },
    null,
    2
  );

// One row per test result. Output logs are left out (multi-line, very long); use JSON for those
const toCsv = (runs: ExecutionGroup[], results: TestRunResult[]) => {
  const header = [
    "Run ID", "Suite", "Installer", "Project", "Version", "Executed At",
    "Test ID", "Test Name", "Status", "Duration", "Error",
  ];

  const rows = runs.flatMap(run =>
    results
      .filter(r => r.runId === run.runId)
      .map(r => [
        run.runId, run.suiteName, run.installerVersion, run.projectName, run.version,
        new Date(r.executedAt).toLocaleString(),
        r.className, r.displayName, r.status, formatDuration(r.durationMs), r.error,
      ])
  );

  // BOM so Excel opens it as UTF-8
  return "﻿" + [header, ...rows].map(r => r.map(csvCell).join(",")).join("\r\n");
};

export default function Executions() {
  const navigate = useNavigate();

  const [loading, setLoading] = useState(false);
  const [groups, setGroups] = useState<ExecutionGroup[]>([]);
  const [results, setResults] = useState<TestRunResult[]>([]);

  // Runs ticked for Save As
  const [selectedRunIds, setSelectedRunIds] = useState<Key[]>([]);
  const [saveOpen, setSaveOpen] = useState(false);
  const [saveFormat, setSaveFormat] = useState<SaveFormat>("json");
  const [saving, setSaving] = useState(false);

  // Installer filter lives in the URL so the Reports page can link here (?installer=1.0)
  const [searchParams, setSearchParams] = useSearchParams();
  const installerFilter = searchParams.get("installer") ?? undefined;

  const setInstallerFilter = (value?: string) => {
    setSearchParams(value ? { installer: value } : {});
  };

  const installers = useMemo(
    () => [...new Set(groups.map(g => g.installerVersion))].sort(),
    [groups]
  );

  const visibleGroups = installerFilter
    ? groups.filter(g => g.installerVersion === installerFilter)
    : groups;

  // Only runs still shown count, so changing the Installer filter never saves hidden runs
  const selectedRuns = visibleGroups.filter(g => selectedRunIds.includes(g.runId));
  const selectedResultCount = selectedRuns.reduce((n, g) => n + g.total, 0);

  const handleSave = async () => {
    if (selectedRuns.length === 0) return;

    const name = selectedRuns.length === 1
      ? `${safeFileName(selectedRuns[0].suiteName)}_${fileStamp(new Date(selectedRuns[0].executedAt))}`
      : `Executions_${selectedRuns.length}_runs_${fileStamp()}`;

    setSaving(true);

    try {
      const saved = saveFormat === "json"
        ? await saveFile(toJson(selectedRuns, results), `${name}.json`,
            "application/json", ".json", "Execution results (JSON)")
        : await saveFile(toCsv(selectedRuns, results), `${name}.csv`,
            "text/csv;charset=utf-8", ".csv", "Execution results (CSV)");

      if (saved) {
        message.success(`Saved ${selectedRuns.length} run(s), ${selectedResultCount} test result(s)`);
        setSaveOpen(false);
      }
    } catch (err) {
      console.error(err);
      message.error("Could not save the file");
    } finally {
      setSaving(false);
    }
  };

  useEffect(() => {
    loadExecutions();
  }, []);

  const loadExecutions = async () => {
    setLoading(true);

    try {
      const res = await axios.get<TestRunResult[]>(
        "http://localhost:5072/api/results"
      );

      const data = res.data;
      setResults(data);

      // 🔥 GROUP BY runId
      const map = new Map<string, ExecutionGroup>();

      data.forEach((r) => {
        if (!map.has(r.runId)) {
          map.set(r.runId, {
            runId: r.runId,
            suiteName: r.suiteName,
            installerVersion: installerOf(r),
            projectName: r.projectName ?? "",
            version: r.version ?? "",
            executedAt: r.executedAt,
            durationMs: 0,
            total: 0,
            passed: 0,
            failed: 0,
            notRun: 0,
          });
        }

        const g = map.get(r.runId)!;

        g.total += 1;
        g.durationMs += r.durationMs ?? 0;

        if (r.status === "Passed") g.passed += 1;
        else if (wasNotRun(r.status)) g.notRun += 1;
        else g.failed += 1;

        // keep latest time
        if (new Date(r.executedAt) > new Date(g.executedAt)) {
          g.executedAt = r.executedAt;
        }
      });

      // Newest run first
      setGroups(
        Array.from(map.values()).sort(
          (a, b) => new Date(b.executedAt).getTime() - new Date(a.executedAt).getTime()
        )
      );
    } catch (err) {
      console.error(err);
    } finally {
      setLoading(false);
    }
  };

  return (
    <div style={{ padding: 20 }}>

      {/* HEADER */}
      <div
        style={{
          display: "flex",
          justifyContent: "space-between",
          alignItems: "center",
          marginBottom: 16,
        }}
      >
        <h2 style={{ margin: 0 }}>Executions</h2>

        <Space>
          <span>Installer</span>
          <Select
            style={{ width: 180 }}
            allowClear
            placeholder="All"
            value={installerFilter}
            onChange={setInstallerFilter}
            options={installers.map(i => ({ value: i, label: i }))}
          />
          <Button
            icon={<SaveOutlined />}
            disabled={selectedRuns.length === 0}
            onClick={() => setSaveOpen(true)}
            title="Tick runs in the table, then save their results to a local file"
          >
            Save As{selectedRuns.length > 0 ? ` (${selectedRuns.length})` : ""}
          </Button>
        </Space>

    </div>

      <Modal
        title="Save execution results"
        open={saveOpen}
        okText="Save"
        confirmLoading={saving}
        onOk={handleSave}
        onCancel={() => setSaveOpen(false)}
      >
        <p>
          {selectedRuns.length} run(s) selected, {selectedResultCount} test result(s).
        </p>
        <Radio.Group
          value={saveFormat}
          onChange={e => setSaveFormat(e.target.value)}
          style={{ display: "flex", flexDirection: "column", gap: 8 }}
        >
          <Radio value="json">JSON: full results, including each test's output log and error</Radio>
          <Radio value="csv">CSV (Excel): one row per test, without output logs</Radio>
        </Radio.Group>
        <p style={{ marginTop: 12, color: "#888", fontSize: 12 }}>
          Chrome and Edge let you choose the folder and file name; other browsers save to Downloads.
        </p>
      </Modal>

      {loading ? (
        <Spin />
      ) : (
        <Table
          rowKey="runId"
          dataSource={visibleGroups}
          rowSelection={{
            selectedRowKeys: selectedRunIds,
            onChange: keys => setSelectedRunIds(keys),
          }}
          onRow={(record) => ({
            onClick: (e) => {
              // Ticking the checkbox selects the run; it must not open it
              if ((e.target as HTMLElement).closest(".ant-table-selection-column")) return;
              navigate(`/executions/${record.runId}`);
            },
            // Rows open the run, so make them look and act like links
            onKeyDown: (e) => {
              if (e.key === "Enter") navigate(`/executions/${record.runId}`);
            },
            tabIndex: 0,
            title: "View execution details",
            style: { cursor: "pointer" },
          })}
        >
          {/* Suite */}
          <Table.Column title="Suite" dataIndex="suiteName" />

          {/* Release / project under test */}
          <Table.Column title="Installer" dataIndex="installerVersion" />
          <Table.Column
            title="Project / Version"
            render={(_, r: ExecutionGroup) =>
              r.projectName ? `${r.projectName} / ${r.version}` : "-"
            }
          />

          {/* Time */}
          <Table.Column
            title="Executed At"
            render={(_, r: ExecutionGroup) =>
              new Date(r.executedAt).toLocaleString()
            }
          />

          {/* How long the whole run took */}
          <Table.Column
            title="Duration"
            render={(_, r: ExecutionGroup) => formatDuration(r.durationMs)}
          />

          {/* Total */}
          <Table.Column title="Total" dataIndex="total" />

          {/* Passed */}
          <Table.Column
            title="Passed"
            render={(_, r: ExecutionGroup) => (
              <Tag color="green">{r.passed}</Tag>
            )}
          />

          {/* Failed */}
          <Table.Column
            title="Failed"
            render={(_, r: ExecutionGroup) => (
              <Tag color="red">{r.failed}</Tag>
            )}
          />

          {/* Not Run */}
          <Table.Column
            title="Not Run"
            render={(_, r: ExecutionGroup) => (
              <Tag>{r.notRun}</Tag>
            )}
          />

          {/* Status */}
          <Table.Column
            title="Status"
            render={(_, r: ExecutionGroup) => {
              if (r.notRun > 0)
                return <Tag color="default">Stopped</Tag>;

              const allPassed = r.failed === 0;

              return (
                <Tag color={allPassed ? "green" : "orange"}>
                  {allPassed ? "Passed" : "Failed"}
                </Tag>
              );
            }}
          />

          {/* Open hint */}
          <Table.Column
            width={40}
            align="center"
            render={() => (
              <span style={{ fontSize: 18, color: "#999" }}>›</span>
            )}
          />
        </Table>
      )}
    </div>
  );
}

// import { useEffect, useState } from "react";
// import { Table, Tag, Collapse } from "antd";
// import axios from "axios";

// type TestRunResult = {
//   id: string;
//   suiteName: string;
//   className: string;
//   displayName: string;
//   status: string;
//   output: string;
//   error: string;
//   executedAt: string;
// };

// export default function Executions() {
//   const [data, setData] = useState<TestRunResult[]>([]);

//   useEffect(() => {
//     axios
//       .get("http://localhost:5072/api/results")
//       .then((res) => setData(res.data));
//   }, []);

//   return (
//     <div style={{ padding: 20 }}>
//       <h2>Executions</h2>

//       <Table
//         rowKey="id"
//         dataSource={data}
//         pagination={{ pageSize: 10 }}
//       >
//         <Table.Column title="Suite" dataIndex="suiteName" />

//         <Table.Column title="Test" dataIndex="displayName" />

//         <Table.Column
//           title="Status"
//           render={(_, r: TestRunResult) => (
//             <Tag color={r.status === "Passed" ? "green" : "red"}>
//               {r.status}
//             </Tag>
//           )}
//         />

//         <Table.Column
//           title="Time"
//           render={(_, r: TestRunResult) =>
//             new Date(r.executedAt).toLocaleString()
//           }
//         />

//         <Table.Column
//           title="Log"
//           render={(_, r: TestRunResult) => (
//             <Collapse
//               items={[
//                 {
//                   key: "1",
//                   label: "View Output",
//                   children: (
//                     <pre>
// {r.output}

// {r.error}
//                     </pre>
//                   ),
//                 },
//               ]}
//             />
//           )}
//         />
//       </Table>
//     </div>
//   );
// }