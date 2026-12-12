import { expect, test } from '@playwright/test'

test('YouTube переходит к уже подготовленной записи после окончания трека', async ({ page }) => {
  test.skip(!process.env.MUSX_LIVE_YOUTUBE, 'Проверка с внешним источником')
  test.setTimeout(150_000)
  // Измеряем события самого медиадекодера, без подмены плеера, сети и часов.
  await page.addInitScript(() => {
    const state = { ended: 0, playing: 0, buffered: 0 }
    Object.assign(window, { transition: state })
    const load = HTMLAudioElement.prototype.load
    HTMLAudioElement.prototype.load = function () {
      if (this.hasAttribute('src')) {
        const prepared = new URL(this.src).searchParams.has('preload')
        if (prepared) {
          this.addEventListener('canplay', () => { state.buffered = performance.now() }, { once: true })
          this.addEventListener('playing', () => { state.playing = performance.now() }, { once: true })
        } else {
          this.addEventListener('ended', () => { state.ended = performance.now() }, { once: true })
        }
      }
      load.call(this)
    }
  })

  const button = (name: string) => page.getByRole('button', { name, exact: true })
  const seek = page.getByRole('slider', { name: 'Позиция воспроизведения' })
  let preparations = 0
  let activations = 0
  page.on('request', request => {
    if (request.method() === 'POST' && request.url().endsWith('/preparations')) preparations++
    if (request.method() === 'PUT' && request.url().includes('/queue/current')) activations++
  })
  await page.goto('/')
  await button('Поиск').click()
  await button('Включить подборку YouTube').click()
  await expect.poll(async () => Number(await seek.inputValue({ timeout: 2000 }).catch(() => '0')),
    { timeout: 80_000 }).toBeGreaterThan(0)
  expect(preparations).toBe(1)
  const duration = Number(await seek.getAttribute('max'))
  await seek.fill(String(duration - 38))
  const events = () => page.evaluate(() => (window as unknown as {
    transition: { ended: number; playing: number; buffered: number }
  }).transition)
  await expect.poll(async () => (await events()).buffered, { timeout: 36_000 }).toBeGreaterThan(0)
  expect(preparations).toBe(2)
  expect(activations).toBe(1)
  await seek.fill(String(duration - 2))
  await expect.poll(async () => (await events()).playing, { timeout: 15_000 }).toBeGreaterThan(0)
  const { ended, playing, buffered } = await events()
  expect(ended).toBeGreaterThan(buffered)
  expect(playing).toBeGreaterThanOrEqual(ended)
  expect(activations).toBe(2)
  expect(preparations).toBe(2)
  await expect.poll(async () => Number(await seek.inputValue()), { timeout: 10_000 }).toBeGreaterThan(1)
  console.log('Переход ended → playing, мс', Math.round(playing - ended))
})
