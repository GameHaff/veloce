using System;
using System.Collections.Generic;
using Veloce.Core.Models;

namespace Veloce.App.ViewModels;

public sealed class SnapshotStatusViewModel
{
    public SnapshotStatusViewModel(SnapshotRecord record) => Record = record;
    public SnapshotRecord Record { get; }
    public string GameName => Record.GameName;
    public string ProcessName => Record.ProcessName;
    public string Id => Record.Id;
    public DateTime CreatedAt => Record.CreatedAt.ToLocalTime();
    public List<SnapshotItem> Items => Record.Items;
    public string StateDisplay => Record.IsRestored ? "시스템 복원됨" : Record.RecoveryRequired
        ? "복원 확인 필요" : Record.IsActive ? "실행 중인 세션" : "비활성 세션";
    public string RecoveryDisplay => Record.RecoveryRequired ? "시스템 복구 필요: 예" : "시스템 복구 필요: 아니요";
    public string PersistenceDisplay => Record.PersistenceFailed
        ? "저장 실패: 예 · 메모리와 디스크 기록이 다를 수 있습니다" : "저장 실패: 아니요";
    public string ReasonDisplay
    {
        get
        {
            var reasons = new List<string>();
            Add(RecoveryReason.OwnerEnded, "세션 소유 프로세스 종료 후 미복원");
            Add(RecoveryReason.ApplyFailed, "설정 적용 실패");
            Add(RecoveryReason.RollbackFailed, "적용 취소 중 복원 실패");
            Add(RecoveryReason.RestoreFailed, "복원 실패");
            Add(RecoveryReason.PersistenceFailed, "스냅샷 저장 실패");
            Add(RecoveryReason.MissingOptimizer, "복원 처리 모듈 없음");
            Add(RecoveryReason.IncompleteMutationJournal, "변경 완료 여부 또는 복원 정보 확인 필요");
            Add(RecoveryReason.LegacyUnknown, "이전 형식 기록 · 종료 원인 미확인");
            Add(RecoveryReason.OwnerUnknown, "세션 소유 프로세스 상태 확인 불가");
            Add(RecoveryReason.SupersededResource, "더 최신 변경이 있어 복원 순서 확인 필요");
            return reasons.Count == 0
                ? (Record.RecoveryReasons == RecoveryReason.None ? "원인: 없음" : "원인: 현재 버전에서 확인할 수 없는 기록")
                : "원인: " + string.Join(" / ", reasons);
            void Add(RecoveryReason flag, string label) { if (Record.RecoveryReasons.HasFlag(flag)) reasons.Add(label); }
        }
    }
}
