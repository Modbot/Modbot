import { useGateHealth } from '@/lib/useGateHealth'

/**
 * The orange bar shown for as long as pretend VRChat is on (pretend VRChat plan, "The guard").
 *
 * On every page of the app shell and the setup wizard, for anyone signed in, beside the sign-in
 * wait banner. It has no close button and no explanation on purpose: the server says whether it is
 * on, and the bar goes the moment it says otherwise.
 */
export function PretendBar() {
  const { gate } = useGateHealth()

  if (!gate?.pretend) return null

  return (
    <div
      role="status"
      className="flex min-h-(--strip-h) w-full items-center gap-2 border-b border-b-(length:--hairline) border-warn/40 bg-warn px-4 py-1 font-medium text-background lg:px-5"
      style={{ fontSize: 'var(--text-small)' }}
    >
      Pretend VRChat is on
    </div>
  )
}
