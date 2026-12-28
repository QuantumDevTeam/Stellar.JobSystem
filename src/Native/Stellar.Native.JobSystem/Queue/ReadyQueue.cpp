// Stellar.JobSystem
// Copyright (c) 2026 QuantumDevTeam
// SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
#include "pch.h"
#include "Queue/ReadyQueue.h"

#include <ranges>

#include "Planning/JobRecord.h"
#include "Queue/Piece.h"

namespace Stellar::Native::JobSystem::Queue
{
    void ReadyQueue::Push(Link<Planning::JobRecord> record)
    {
        _buckets[record.Priority].push_back(&record);
        ++_count;
        _fresh += (static_cast<uint64_t>(record.Count) + record.Grain - 1) / record.Grain;
    }

    uint64_t ReadyQueue::TakeFresh() noexcept
    {
        return std::exchange(_fresh, 0);
    }

    void ReadyQueue::Remove(Link<Planning::JobRecord> record)
    {
        const auto bucket = _buckets.find(record.Priority);
        if (bucket == _buckets.end()) return;

        const auto it = std::ranges::find(bucket->second, &record);
        if (it == bucket->second.end()) return;

        bucket->second.erase(it);
        if (bucket->second.empty()) _buckets.erase(bucket);
        --_count;
    }

    void ReadyQueue::Cut(
        Link<Planning::JobRecord> record,
        Link<std::vector<Piece>> pieces,
        uint32_t batch,
        uint32_t threads
    )
    {
        threads = std::max<uint32_t>(1, threads);

        // Every thread gets a share of a big job: a batch never takes more than its part of the pieces left
        const uint32_t piecesLeft = (record.Count - record.NextPart + record.Grain - 1) / record.Grain;
        const uint32_t share = std::max<uint32_t>(1, piecesLeft / threads);
        uint32_t taken = 0;

        while (taken < share && pieces.size() < batch && record.NextPart < record.Count)
        {
            const uint32_t begin = record.NextPart;
            const uint32_t end = std::min(record.Count, begin + record.Grain);
            record.NextPart = end;
            pieces.push_back({
                .Record = &record,
                .Begin = begin,
                .End = end,
            });  // NOLINT(clang-diagnostic-missing-designated-field-initializers)
            ++taken;
        }
        record.Status = Contracts::JobStatus::Running;

        if (record.NextPart == record.Count) Remove(record);
    }

    bool ReadyQueue::TakeBatch(Link<std::vector<Piece>> pieces, uint32_t batch, uint32_t threads)
    {
        pieces.clear();
        if (_buckets.empty()) return false;

        Cut(*_buckets.begin()->second.front(), pieces, batch, threads);
        return !pieces.empty();
    }

    bool ReadyQueue::TakeBatchOf(
        Link<Planning::JobRecord> record,
        Link<std::vector<Piece>> pieces,
        uint32_t batch,
        uint32_t threads
    )
    {
        pieces.clear();
        Cut(record, pieces, batch, threads);
        return !pieces.empty();
    }

    Ptr<Planning::JobRecord> ReadyQueue::FindFirst(
        const std::function<bool(Link<const Planning::JobRecord>)>& which) const
    {
        for (const auto& records : _buckets | std::views::values)
        {
            const auto it = std::ranges::find_if(records, [&](const Planning::JobRecord* record)
            {
                return which(*record);
            });
            if (it != records.end()) return *it;
        }
        return nullptr;
    }

    uint32_t ReadyQueue::GetCount() const noexcept
    {
        return _count;
    }

    bool ReadyQueue::IsEmpty() const noexcept
    {
        return _count == 0;
    }
}
