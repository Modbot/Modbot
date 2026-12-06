/** One person's captcha on the At the gate card: "Done · 1 try", "Not done · 3 tries", "Not done". */
export function captchaStanding(passed: boolean, tries: number): string {
  const done = passed ? 'Done' : 'Not done'

  if (tries <= 0) return done

  return `${done} · ${tries} ${tries === 1 ? 'try' : 'tries'}`
}
