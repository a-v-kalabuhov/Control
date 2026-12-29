// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises } from '@vue/test-utils'
import { createNotificationSound } from '../notificationSound'

let context
let tones

class FakeAudioContext {
  constructor() {
    this.state = 'suspended'
    this.currentTime = 0
    this.destination = {}
    context = this
  }

  async resume() {
    this.state = 'running'
  }

  close() {
    this.state = 'closed'
  }

  createOscillator() {
    return { frequency: {}, connect: node => node, start: () => { tones += 1 }, stop: () => {} }
  }

  createGain() {
    return {
      gain: { setValueAtTime: () => {}, exponentialRampToValueAtTime: () => {} },
      connect: node => node
    }
  }
}

describe('notificationSound', () => {
  let sound

  const create = (AudioContextClass = FakeAudioContext) =>
    createNotificationSound({ AudioContextClass, storage: localStorage })
  const touch = async (type = 'pointerdown') => {
    document.dispatchEvent(new Event(type))
    await flushPromises()
  }

  beforeEach(() => {
    localStorage.clear()
    tones = 0
    context = null
  })

  afterEach(() => sound?.dispose())

  it('пока браузер не разрешил — полоска нужна, звука нет', () => {
    sound = create()
    expect(sound.needsUnlock.value).toBe(true)
    sound.play(5)
    expect(tones).toBe(0)
    expect(localStorage.getItem('notification_sound_id')).toBeNull()
  })

  it.each(['pointerdown', 'pointerup'])('%s включает звук', async type => {
    sound = create()
    await touch(type)
    expect(context.state).toBe('running')
    expect(sound.needsUnlock.value).toBe(false)
  })

  it('один сигнал из двух тонов на уведомление', async () => {
    sound = create()
    await touch()
    sound.play(5)
    sound.play(5)
    expect(tones).toBe(2)
    expect(localStorage.getItem('notification_sound_id')).toBe('5')
  })

  it('уже прозвучавшее в другой вкладке не повторяется', async () => {
    localStorage.setItem('notification_sound_id', '7')
    sound = create()
    await touch()
    sound.play(5)
    expect(tones).toBe(0)
  })

  it('без AudioContext — ни полоски, ни ошибки', () => {
    sound = create(null)
    expect(sound.needsUnlock.value).toBe(false)
    expect(() => sound.play(1)).not.toThrow()
  })

  it('AudioContext не создался — ни полоски, ни ошибки', async () => {
    const Broken = class {
      constructor() {
        throw new Error('NotSupportedError')
      }
    }
    sound = create(Broken)
    expect(sound.needsUnlock.value).toBe(false)
    await touch()
    expect(() => sound.play(1)).not.toThrow()
  })

  it('dispose снимает слушателей и закрывает контекст', async () => {
    sound = create()
    const resume = vi.spyOn(context, 'resume')
    sound.dispose()
    await touch()
    expect(resume).not.toHaveBeenCalled()
    expect(context.state).toBe('closed')
  })
})
