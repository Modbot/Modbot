import { useCallback, useEffect, useState } from 'react'
import { EmptyRow } from '@/components/PanelGrid'
import { Card } from '@/components/ui/card'
import { api, ApiError, type PointsList } from '@/lib/api'
import { formatDay } from '@/lib/format'
import { openSubject } from '@/lib/subject'

/**
 * Everybody's points for coming to events, most first. Reading needs See profiles; a row opens the
 * person.
 */
export function Points() {
  const [list, setList] = useState<PointsList | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(() => {
    return api
      .points()
      .then((next) => {
        setList(next)
        setError(null)
      })
      .catch((e: unknown) =>
        setError(e instanceof ApiError && e.status === 403 ? 'You do not have permission to see this.' : 'Could not load the points.'),
      )
  }, [])

  useEffect(() => {
    void load()
  }, [load])

  if (error) {
    return (
      <Card>
        <EmptyRow tone="danger" onTryAgain={load}>{error}</EmptyRow>
      </Card>
    )
  }

  if (!list) {
    return (
      <Card>
        <EmptyRow tone="loading" />
      </Card>
    )
  }

  if (list.people.length === 0) {
    return (
      <Card>
        <EmptyRow>No points yet.</EmptyRow>
      </Card>
    )
  }

  return (
    <Card>
      <ul className="flex flex-col">
        {list.people.map((row) => (
          <li
            key={row.userId}
            className="flex min-h-(--row-h) flex-wrap items-center gap-x-3 gap-y-1 border-t border-t-(length:--hairline) px-(--panel-pad) py-1.5 first:border-t-0"
            style={{ fontSize: 'var(--text-small)' }}
          >
            <button
              type="button"
              title={row.userId}
              onClick={() => openSubject({ kind: 'person', id: row.userId })}
              className="min-w-0 break-words rounded-sm text-left font-medium hover:underline focus-visible:outline-2 focus-visible:outline-ring"
            >
              {row.name ?? row.userId}
            </button>
            <span className="flex-1" />
            <span className="text-muted-foreground">
              Last <span className="font-mono">{formatDay(row.lastAt)}</span>
            </span>
            <span className="font-mono">{row.total}</span>
          </li>
        ))}
      </ul>
    </Card>
  )
}
