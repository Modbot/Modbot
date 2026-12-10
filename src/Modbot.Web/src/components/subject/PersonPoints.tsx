import { useEffect, useState } from 'react'
import { Panel } from '@/components/subject/shared'
import { api, type PersonPoints as Points } from '@/lib/api'
import { formatDay, plural } from '@/lib/format'

/**
 * The points a person has earned for coming to events: the total, and the latest awards with the
 * date of the event and the reason. Staff only -- the read needs See profiles.
 *
 * Hidden while there is nothing to show -- no award yet -- and when the read fails, because it is a
 * mark beside the visits and the visits already say so when they cannot load.
 */
export function PersonPoints({ userId }: { userId: string }) {
  const [points, setPoints] = useState<Points | null>(null)

  useEffect(() => {
    let cancelled = false
    api
      .personPoints(userId)
      .then((next) => {
        if (!cancelled) setPoints(next)
      })
      .catch(() => {
        if (!cancelled) setPoints(null)
      })
    return () => {
      cancelled = true
    }
  }, [userId])

  if (!points || points.awards === 0) return null

  return (
    <Panel title="Points">
      <div className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
        <div>
          {points.total} {plural(points.total, 'point')}
        </div>
        <ul className="flex flex-col gap-1">
          {points.latest.map((award) => (
            <li key={`${award.occurrenceStartsAt}-${award.reason}`}>
              {formatDay(award.occurrenceStartsAt)}: {award.points} {plural(award.points, 'point')}, {award.reason}
            </li>
          ))}
        </ul>
      </div>
    </Panel>
  )
}
