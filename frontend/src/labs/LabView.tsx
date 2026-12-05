import { useEffect, useState } from 'react'
import { Navigate, useLocation } from 'react-router-dom'
import type { ApiResult } from '../api/http'
import type { LabDevUser } from './api'
import type { StudentLabView } from './types'
import LabContent from './LabContent'

type LabViewProps = {
    labId: string
    user: LabDevUser
    load: (
        labId: string,
        user: LabDevUser,
    ) => Promise<ApiResult<StudentLabView>>
}

type LoadState =
    | { status: 'loading' }
    | { status: 'success'; lab: StudentLabView }
    | {
        status: 'error'
        message: string
        httpStatus: number
    }

export default function LabView({
    labId,
    user,
    load,
}: LabViewProps) {
    const location = useLocation()
    const returnPath = location.pathname + location.search

    const [state, setState] = useState<LoadState>({
        status: 'loading',
    })

    useEffect(() => {
        let active = true

        setState({ status: 'loading' })

        async function loadLab() {
            const result = await load(labId, user)

            if (!active) {
                return
            }

            if (result.ok) {
                setState({
                    status: 'success',
                    lab: result.data,
                })
            } else {
                setState({
                    status: 'error',
                    message: result.error.message,
                    httpStatus: result.error.status,
                })
            }
        }

        void loadLab()

        return () => {
            active = false
        }
    }, [labId, user, load])

    if (state.status === 'loading') {
        return <p role="status">Učitavanje laboratorije…</p>
    }

    if (state.status === 'error') {
        if (state.httpStatus === 401) {
            return (
                <Navigate
                    to="/login"
                    replace
                    state={{ from: returnPath }}
                />
            )
        }

        return <p role="alert">{state.message}</p>
    }

    return <LabContent lab={state.lab} />
}