// Janela "Abrir sessão": o ID digitado abre direto; enquanto digita, as sessões
// salvas aparecem filtradas por atualização, e ↑↓ + Enter escolhem uma delas.
import { createMemo, For, Show } from "solid-js"
import { COLORS, COMMANDS, LAYOUT, LIMITS, TEXT } from "../constants"
import type { SessionMetadataPayload } from "../protocol/schema"
import { sessionSuggestionDetail } from "../state/sessionTabs"
import { windowBounds } from "./menuLayout"
import { markerOf } from "./theme"

interface SessionOpenModalProps {
  readonly query: string
  readonly index: number
  readonly suggestions: readonly SessionMetadataPayload[]
  readonly onType: (value: string) => void
  readonly onSubmit: () => void
  readonly onCancel: () => void
  readonly onPick: (sessionId: string) => void
}

export function SessionOpenModal(props: SessionOpenModalProps) {
  const bounds = createMemo(() =>
    windowBounds(props.index, props.suggestions.length, LAYOUT.sessionModalMaxRows)
  )
  const rows = createMemo(() => props.suggestions.slice(bounds().start, bounds().end))
  const height = () =>
    LAYOUT.sessionModalHeaderLines +
    Math.max(LIMITS.minimumRows, rows().length) +
    LAYOUT.sessionModalFooterLines

  return (
    <box
      border
      borderStyle={COMMANDS.apiValues.single}
      borderColor={COLORS.accent}
      style={{
        width: LAYOUT.fullWidth,
        height: height(),
        flexDirection: COMMANDS.apiValues.column,
        backgroundColor: COLORS.background,
        paddingLeft: LAYOUT.one,
        paddingRight: LAYOUT.one
      }}
    >
      <box
        style={{
          width: LAYOUT.fullWidth,
          height: LAYOUT.lineHeight,
          flexDirection: COMMANDS.apiValues.row
        }}
      >
        <text content={TEXT.sessionOpen.title} fg={COLORS.accent} />
        <box style={{ flexGrow: LAYOUT.one }} />
        <box
          style={{ width: LAYOUT.searchBoxWidth, height: LAYOUT.lineHeight }}
          onMouseDown={props.onCancel}
        >
          <text content={TEXT.sessionOpen.close} fg={COLORS.muted} />
        </box>
      </box>

      <box
        style={{
          width: LAYOUT.fullWidth,
          height: LAYOUT.lineHeight,
          flexDirection: COMMANDS.apiValues.row
        }}
      >
        <text content={TEXT.sessionOpen.label} fg={COLORS.muted} />
        <input
          value={props.query}
          focused
          placeholder={TEXT.sessionOpen.placeholder}
          placeholderColor={COLORS.muted}
          style={{
            flexGrow: LAYOUT.one,
            backgroundColor: COLORS.panelAlt,
            textColor: COLORS.text
          }}
          onInput={props.onType}
          onSubmit={props.onSubmit}
        />
      </box>

      <box style={{ height: LAYOUT.one }} />

      <Show
        when={props.suggestions.length > LAYOUT.zero}
        fallback={<text content={TEXT.sessionOpen.empty} fg={COLORS.muted} />}
      >
        <For each={rows()}>
          {(session, offset) => {
            const selected = () => bounds().start + offset() === props.index

            return (
              <box
                style={{
                  width: LAYOUT.fullWidth,
                  height: LAYOUT.lineHeight,
                  flexDirection: COMMANDS.apiValues.row,
                  backgroundColor: selected() ? COLORS.panelAlt : COLORS.panel,
                  paddingLeft: LAYOUT.one,
                  paddingRight: LAYOUT.one
                }}
                onMouseDown={() => props.onPick(session.id)}
              >
                <box style={{ width: LAYOUT.labelWidth, height: LAYOUT.lineHeight }}>
                  <text
                    content={`${markerOf(selected(), selected())}${TEXT.common.separator}${session.id}`}
                    fg={selected() ? COLORS.accent : COLORS.text}
                  />
                </box>
                <box style={{ flexGrow: LAYOUT.one, height: LAYOUT.lineHeight }}>
                  <text
                    content={sessionSuggestionDetail(session)}
                    fg={COLORS.muted}
                    textAlign={COMMANDS.apiValues.right}
                    style={{ width: LAYOUT.fullWidth }}
                  />
                </box>
              </box>
            )
          }}
        </For>
      </Show>

      <box style={{ height: LAYOUT.one }} />
      <text content={TEXT.sessionOpen.hint} fg={COLORS.muted} />
      <text content={TEXT.sessionOpen.unknownHint} fg={COLORS.muted} />
    </box>
  )
}
