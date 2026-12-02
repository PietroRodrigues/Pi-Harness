// Barra de abas no topo da TUI. A New session permanece em memória até o
// primeiro prompt; o × exclui a sessão e o + cria outro draft.
import { useTerminalDimensions } from "@opentui/solid"
import { createMemo, For, Show } from "solid-js"
import { COLORS, COMMANDS, GLYPHS, LAYOUT, LIMITS, TEXT } from "../constants"
import {
  shortSessionId,
  visibleTabWindow,
  type SessionTabsState
} from "../state/sessionTabs"

interface TabBarProps {
  readonly state: SessionTabsState
  readonly onActivate: (sessionId: string) => void
  readonly onClose: (sessionId: string) => void
  readonly onNew: () => void
  readonly onCycle: (delta: -1 | 1) => void
}

export function TabBar(props: TabBarProps) {
  const dimensions = useTerminalDimensions()
  const maxTabs = () =>
    Math.max(
      LAYOUT.one,
      Math.floor((dimensions().width - LAYOUT.tabChromeWidth) / LAYOUT.sessionTabSlotWidth)
    )
  const window = createMemo(() => visibleTabWindow(props.state, maxTabs()))
  const visible = createMemo(() => props.state.tabs.slice(window().start, window().end))

  return (
    <box
      style={{
        width: LAYOUT.fullWidth,
        height: LAYOUT.tabBarHeight,
        flexDirection: COMMANDS.apiValues.row,
        backgroundColor: COLORS.background
      }}
    >
      <Show when={window().start > LAYOUT.zero}>
        <box
          style={{ width: LAYOUT.two, height: LAYOUT.tabBarHeight }}
          onMouseDown={() => props.onCycle(-1)}
        >
          <text content={GLYPHS.chevronLeft} fg={COLORS.muted} />
        </box>
      </Show>

      <For each={visible()}>
        {sessionId => {
          const active = () => props.state.activeId === sessionId

          return (
            <box
              style={{
                width: LAYOUT.sessionTabSlotWidth,
                height: LAYOUT.tabBarHeight,
                flexDirection: COMMANDS.apiValues.row,
                backgroundColor: active() ? COLORS.panelAlt : COLORS.panel,
                paddingLeft: LAYOUT.one,
                paddingRight: LAYOUT.one
              }}
              onMouseDown={() => props.onActivate(sessionId)}
            >
              <box style={{ flexGrow: LAYOUT.one, height: LAYOUT.lineHeight }}>
                <text
                  content={
                    props.state.labels[sessionId]?.slice(LAYOUT.zero, LIMITS.sessionTabTitleChars) ??
                    shortSessionId(sessionId)
                  }
                  fg={active() ? COLORS.accent : COLORS.muted}
                />
              </box>
              <box
                style={{ width: LAYOUT.one, height: LAYOUT.lineHeight }}
                onMouseDown={event => {
                  event.stopPropagation()
                  props.onClose(sessionId)
                }}
              >
                <text content={GLYPHS.close} fg={COLORS.muted} />
              </box>
            </box>
          )
        }}
      </For>

      <Show when={window().end < props.state.tabs.length}>
        <box
          style={{ width: LAYOUT.two, height: LAYOUT.tabBarHeight }}
          onMouseDown={() => props.onCycle(1)}
        >
          <text content={GLYPHS.chevronRight} fg={COLORS.muted} />
        </box>
      </Show>

      <box
        style={{
          width: LAYOUT.two,
          height: LAYOUT.tabBarHeight,
          backgroundColor: COLORS.panel
        }}
        onMouseDown={props.onNew}
      >
        <text content={GLYPHS.plus} fg={COLORS.accent} />
      </box>

      <box style={{ flexGrow: LAYOUT.one }} />
      <Show when={props.state.tabs.length === LAYOUT.zero}>
        <text content={TEXT.tabs.hint} fg={COLORS.muted} />
      </Show>
    </box>
  )
}
