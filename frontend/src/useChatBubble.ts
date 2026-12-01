import { computed, onMounted, onUnmounted, ref } from 'vue'

export function useChatBubble(open: () => void) {
  const position = ref<{ x: number; y: number }>()
  const moving = ref(false)
  const button = ref<HTMLButtonElement>()
  let gesture: { id: number; x: number; y: number; left: number; top: number } | undefined
  let suppressClickUntil = 0

  function clamp(x: number, y: number) {
    const navTop = document.querySelector('.mobile-nav')?.getBoundingClientRect().top || window.innerHeight
    const width = button.value?.offsetWidth ?? 51
    const height = button.value?.offsetHeight ?? 51
    return {
      x: Math.max(10, Math.min(window.innerWidth - width - 10, x)),
      y: Math.max(10, Math.min(navTop - height - 10, y)),
    }
  }
  function resize() {
    if (position.value) position.value = clamp(position.value.x, position.value.y)
  }
  onMounted(() => window.addEventListener('resize', resize))
  onUnmounted(() => window.removeEventListener('resize', resize))

  function start(event: PointerEvent) {
    if (event.button !== 0 || !event.isPrimary || !matchMedia('(max-width: 850px)').matches || !button.value) return
    const { left, top } = button.value.getBoundingClientRect()
    gesture = { id: event.pointerId, x: event.clientX, y: event.clientY, left, top }
    button.value.setPointerCapture(event.pointerId)
  }
  function move(event: PointerEvent) {
    if (gesture?.id !== event.pointerId) return
    const dx = event.clientX - gesture.x
    const dy = event.clientY - gesture.y
    if (!moving.value && Math.hypot(dx, dy) < 7) return
    moving.value = true
    position.value = clamp(gesture.left + dx, gesture.top + dy)
  }
  function finish(event: PointerEvent) {
    if (gesture?.id !== event.pointerId) return
    gesture = undefined
    if (moving.value && position.value) {
      const midpoint = (position.value.x + (button.value?.offsetWidth ?? 51) / 2)
      position.value = clamp(midpoint < innerWidth / 2 ? 10 : innerWidth, position.value.y)
      suppressClickUntil = performance.now() + 350
    }
    moving.value = false
  }
  function click(event: MouseEvent) {
    if (event.detail === 0 || performance.now() >= suppressClickUntil) open()
  }
  const style = computed(() => position.value && { '--bubble-x': `${position.value.x}px`, '--bubble-y': `${position.value.y}px` })
  return { button, style, moving, start, move, finish, click }
}
