import React, { useEffect, useState, useCallback } from 'react';
import { RefreshCw, Swords, Map, Trophy, Clock } from 'lucide-react';

export default function BattleLogsPanel({ apiBase, adminApiKey = '' }) {
  const [logs, setLogs] = useState([]);
  const [maps, setMaps] = useState([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  const loadData = useCallback(async (signal) => {
    setLoading(true);
    setError('');
    try {
      const keyHeader = adminApiKey ? { 'x-admin-key': adminApiKey } : {};
      const [logsResp, mapsResp] = await Promise.all([
        fetch(`${apiBase}/game/battle-logs?limit=50`, { signal, headers: keyHeader }),
        fetch(`${apiBase}/game/maps`, { signal }),
      ]);
      if (!logsResp.ok || !mapsResp.ok) {
        throw new Error(`HTTP error (${logsResp.status}/${mapsResp.status})`);
      }
      const [logsText, mapsText] = await Promise.all([logsResp.text(), mapsResp.text()]);
      const logsRes = logsText ? JSON.parse(logsText) : {};
      const mapsRes = mapsText ? JSON.parse(mapsText) : {};
      if (logsRes.ok) setLogs(logsRes.logs || []);
      if (mapsRes.ok) setMaps(mapsRes.maps || []);
    } catch (err) {
      if (err && err.name === 'AbortError') return;
      setError(`Không tải được dữ liệu từ server: ${err.message}`);
    } finally {
      setLoading(false);
    }
  }, [apiBase, adminApiKey]);

  useEffect(() => {
    const controller = new AbortController();
    loadData(controller.signal);
    return () => controller.abort();
  }, [loadData]);

  const wins = logs.filter((l) => l.status === 'win').length;
  const losses = logs.filter((l) => l.status === 'lose').length;
  const readyMaps = maps.filter((m) => m.unitySceneReady).length;

  return (
    <div className="space-y-6">
      <div className="flex flex-wrap items-center justify-between gap-4">
        <div>
          <h2 className="text-2xl font-bold text-white flex items-center gap-2">
            <Swords className="w-6 h-6 text-cyan-400" />
            Lịch Sử Chiến Đấu &amp; Bản Đồ Thế Giới
          </h2>
          <p className="text-sm text-slate-400">
            Theo dõi Battle Log thời gian thực từ server và trạng thái toàn bộ {maps.length} bản đồ `.glb` trong `RawAssets/`.
          </p>
        </div>
        <button
          onClick={() => loadData()}
          disabled={loading}
          className="flex items-center gap-2 px-4 py-2 rounded-lg bg-cyan-500 hover:bg-cyan-400 text-slate-950 font-semibold text-sm disabled:opacity-60"
        >
          <RefreshCw className={`w-4 h-4 ${loading ? 'animate-spin' : ''}`} />
          Làm mới
        </button>
      </div>

      {error && (
        <div className="bg-rose-500/15 border border-rose-500/40 text-rose-200 px-4 py-3 rounded-lg text-sm">
          {error}
        </div>
      )}

      {/* Stats Row */}
      <div className="grid grid-cols-1 md:grid-cols-4 gap-4">
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-4">
          <div className="text-xs text-slate-400">Tổng trận ghi nhận</div>
          <div className="text-2xl font-bold text-white mt-1">{logs.length}</div>
        </div>
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-4">
          <div className="text-xs text-emerald-400 flex items-center gap-1"><Trophy className="w-3.5 h-3.5" /> Thắng</div>
          <div className="text-2xl font-bold text-emerald-400 mt-1">{wins}</div>
        </div>
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-4">
          <div className="text-xs text-rose-400">Thua</div>
          <div className="text-2xl font-bold text-rose-400 mt-1">{losses}</div>
        </div>
        <div className="bg-slate-900 border border-slate-800 rounded-xl p-4">
          <div className="text-xs text-cyan-400 flex items-center gap-1"><Map className="w-3.5 h-3.5" /> Map Unity sẵn sàng</div>
          <div className="text-2xl font-bold text-cyan-400 mt-1">{readyMaps} / {maps.length}</div>
        </div>
      </div>

      {/* Battle Logs Table */}
      <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-hidden">
        <div className="px-5 py-3 border-b border-slate-800 font-semibold text-white">
          Battle Logs Gần Nhất
        </div>
        {logs.length === 0 ? (
          <div className="p-8 text-center text-slate-400 text-sm">
            Chưa có trận đấu nào được ghi nhận. Bấm nút <strong>Battle</strong> trong Unity Client để bắt đầu!
          </div>
        ) : (
          <div className="overflow-x-auto">
            <table className="w-full text-sm text-left">
              <thead className="bg-slate-950/70 text-slate-400 text-xs uppercase">
                <tr>
                  <th className="px-4 py-3">Trainer</th>
                  <th className="px-4 py-3">Chế độ</th>
                  <th className="px-4 py-3">Màn / Đối thủ</th>
                  <th className="px-4 py-3">Kết quả</th>
                  <th className="px-4 py-3">Lượt</th>
                  <th className="px-4 py-3">Phần thưởng</th>
                  <th className="px-4 py-3">Thời gian</th>
                </tr>
              </thead>
              <tbody className="divide-y divide-slate-800">
                {logs.map((l) => (
                  <tr key={l.battleId} className="hover:bg-slate-800/40">
                    <td className="px-4 py-3">
                      <div className="font-semibold text-white">{l.trainerName || l.accountCode}</div>
                      <div className="text-xs text-slate-500">{l.accountCode}</div>
                    </td>
                    <td className="px-4 py-3 uppercase text-xs font-semibold text-cyan-400">{l.mode}</td>
                    <td className="px-4 py-3">
                      <div className="text-slate-200">{l.stageLabel}</div>
                      <div className="text-xs text-slate-400">{l.enemySummary}</div>
                    </td>
                    <td className="px-4 py-3">
                      <span
                        className={`px-2 py-0.5 rounded-full text-xs font-semibold uppercase ${
                          l.status === 'win'
                            ? 'bg-emerald-500/20 text-emerald-300'
                            : l.status === 'lose'
                            ? 'bg-rose-500/20 text-rose-300'
                            : 'bg-amber-500/20 text-amber-300'
                        }`}
                      >
                        {l.status}
                      </span>
                    </td>
                    <td className="px-4 py-3 text-slate-300">{l.turns || 0}</td>
                    <td className="px-4 py-3 text-xs text-amber-300">
                      {l.rewardGold > 0 || l.rewardDiamonds > 0 || l.rewardExp > 0
                        ? `+${l.rewardGold}G / +${l.rewardDiamonds}💎 / +${l.rewardExp}EXP`
                        : '—'}
                      {l.capturedPetId > 0 && <div className="text-emerald-400">Caught #{l.capturedPetId}</div>}
                    </td>
                    <td className="px-4 py-3 text-xs text-slate-400 whitespace-nowrap">
                      <Clock className="w-3 h-3 inline mr-1" />
                      {l.createdAt ? new Date(l.createdAt).toLocaleString() : '—'}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {/* World Maps Registry */}
      <div className="bg-slate-900 border border-slate-800 rounded-xl p-5">
        <div className="font-semibold text-white mb-3">Danh Sách Bản Đồ Thế Giới (`RawAssets/Models_3D/Maps/`)</div>
        <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
          {maps.map((mp) => (
            <div key={mp.id} className="bg-slate-950/60 border border-slate-800 rounded-lg p-3 text-xs flex items-center justify-between">
              <div className="min-w-0 pr-2">
                <div className="font-semibold text-slate-100 truncate">{mp.id}</div>
                <div className="text-slate-500">{mp.sizeMB} MB</div>
              </div>
              <span
                className={`px-2 py-0.5 rounded text-[11px] font-semibold whitespace-nowrap ${
                  mp.unitySceneReady ? 'bg-emerald-500/20 text-emerald-300' : 'bg-slate-800 text-slate-400'
                }`}
              >
                {mp.unitySceneReady ? 'Unity Scene' : 'GLB Ready'}
              </span>
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}
