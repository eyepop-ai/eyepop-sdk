use std::collections::VecDeque;
use std::sync::{Mutex, MutexGuard, PoisonError};

use tokio::sync::oneshot;

/// Ready once the photo that waits for it may be sent again.
pub(crate) type RoomFreed = oneshot::Receiver<()>;

/// EyePop paces a list by refusing a photo with `queue_full`. That photo waits until another of
/// the list leaves the socket.
#[derive(Default)]
pub(crate) struct Room {
    occupancy: Mutex<Occupancy>,
}

#[derive(Default)]
struct Occupancy {
    photos_on_socket: usize,
    photos_left: u64,
    waiting_for_room: VecDeque<oneshot::Sender<()>>,
}

impl Room {
    pub(crate) fn enter(&self) {
        self.occupancy().photos_on_socket += 1;
    }

    /// Taken once a photo has been sent and given back to `refused`: what left before then made
    /// room that EyePop had already counted.
    pub(crate) fn photos_left(&self) -> u64 {
        self.occupancy().photos_left
    }

    /// `None` when no other photo can make room, so that this one stays and has to `leave`.
    pub(crate) fn refused(&self, photos_left_before: u64) -> Option<RoomFreed> {
        let mut occupancy = self.occupancy();
        let another_left_already = occupancy.photos_left != photos_left_before;
        if !another_left_already && occupancy.photos_on_socket == 1 {
            return None;
        }
        occupancy.photos_on_socket -= 1;
        let (free, room_freed) = oneshot::channel();
        if another_left_already {
            let _ = free.send(());
        } else {
            occupancy.waiting_for_room.push_back(free);
        }
        Some(room_freed)
    }

    pub(crate) fn leave(&self) {
        let mut occupancy = self.occupancy();
        occupancy.photos_on_socket -= 1;
        occupancy.photos_left += 1;
        if let Some(next_waiting) = occupancy.waiting_for_room.pop_front() {
            let _ = next_waiting.send(());
        }
    }

    fn occupancy(&self) -> MutexGuard<'_, Occupancy> {
        self.occupancy
            .lock()
            .unwrap_or_else(PoisonError::into_inner)
    }
}
