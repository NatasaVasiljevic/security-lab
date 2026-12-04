import { Component } from 'react'
import type { ReactNode } from 'react'

type Props = { children: ReactNode }
type State = { failed: boolean }

/**
 * Last line of containment for a Team 21 workspace (ACC-01, ACC-06). Expected API failures are
 * Team21Result values and never reach this; it only catches an unexpected error while React renders
 * the subtree, so the rest of the application keeps working.
 *
 * React error boundaries do not catch errors in event handlers or async code; those go through the
 * Result Pattern transport and useTeam21Action. Nothing of the error is shown or logged here (React
 * reports it in development). The fallback is fixed text. "Učitaj ponovo" mounts the workspace again
 * from empty state, so it only reads; no change is sent again. Callers key the boundary by user, so a
 * logout or another sign-in never inherits its state.
 */
export default class Team21ErrorBoundary extends Component<Props, State> {
  state: State = { failed: false }

  static getDerivedStateFromError(): State {
    return { failed: true }
  }

  render() {
    if (!this.state.failed) return this.props.children

    return (
      <div className="form-error" role="alert">
        <p>Prikaz nije uspeo zbog neočekivane greške. Podaci nisu prikazani.</p>
        <button type="button" className="secondary" onClick={() => this.setState({ failed: false })}>
          Učitaj ponovo
        </button>
      </div>
    )
  }
}
