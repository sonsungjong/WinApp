#pragma once
#include "../Views/PointerView.h"
class PointerPresenter final {
public:
    static bool Click(const PointerModel& target,int count,Permission valid) noexcept {
        return (count==1||count==2) && target.Matches() && PointerView::Click(target.point,count,valid);
    }
};
